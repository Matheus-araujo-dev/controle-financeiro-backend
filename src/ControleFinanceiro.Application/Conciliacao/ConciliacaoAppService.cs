using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Conciliacao;

public sealed class ConciliacaoAppService(IAppDbContext dbContext, ConciliacaoBancariaSugestaoService llmSugestao)
{
    private const int MaxFileBytes = 5 * 1024 * 1024;

    public async Task<ConciliacaoDetalheResponse?> IniciarAsync(
        Guid contaBancariaId,
        string nomeArquivo,
        Stream conteudo,
        CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasBancarias.AsNoTracking()
            .Where(c => c.Id == contaBancariaId).Select(c => new { c.Ativo }).SingleOrDefaultAsync(cancellationToken);
        if (conta is null)
            return null;
        // Como a tela (que só oferece contas ativas): conta inativa não recebe conciliação nova.
        if (!conta.Ativo)
            throw ValidationExceptionFactory.Create("ContaBancariaId", "Conta bancária inativa não pode ser conciliada. Reative a conta antes.");

        var buffer = new MemoryStream();
        await conteudo.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length == 0 || buffer.Length > MaxFileBytes)
            throw ValidationExceptionFactory.Create("Arquivo", "O arquivo deve ter conteudo e no maximo 5 MB.");
        buffer.Position = 0;

        var extension = Path.GetExtension(nomeArquivo).ToLowerInvariant();
        var formato = extension switch
        {
            ".ofx" => FormatoArquivo.Ofx,
            ".csv" => FormatoArquivo.Csv,
            _ => throw ValidationExceptionFactory.Create("Arquivo", "Formato nao suportado. Use OFX ou CSV.")
        };

        var (lidas, linhasIgnoradas) = formato == FormatoArquivo.Ofx ? (ParseOfx(buffer), 0) : ParseCsv(buffer);
        // Lançamentos de valor zero não têm o que conciliar (ARQ-04: o item exige valor).
        var linhas = lidas.Where(l => l.Valor != 0).ToList();

        if (linhas.Count > MaximoLinhasExtrato)
            throw ValidationExceptionFactory.Create(
                "Arquivo",
                $"O extrato tem {linhas.Count} lançamentos; o máximo por arquivo é {MaximoLinhasExtrato}. Divida o período em arquivos menores.");

        if (linhas.Count == 0)
            throw ValidationExceptionFactory.Create(
                "Arquivo",
                formato == FormatoArquivo.Csv
                    ? $"Nenhuma transação encontrada no arquivo. Formato aceito: {ExtratoCsvReader.FormatoAceito}"
                    : "Nenhuma transação encontrada no arquivo.");

        var dataInicio = linhas.Min(l => l.Data);
        var dataFim = linhas.Max(l => l.Data);
        var itens = linhas
            .Select(l => ItemConciliacao.Criar(l.Data, string.IsNullOrWhiteSpace(l.Descricao) ? "(sem descrição)" : l.Descricao, l.Valor, l.Documento))
            .ToList();

        var conciliacao = Domain.Conciliacao.Conciliacao.Criar(nomeArquivo, formato, contaBancariaId, dataInicio, dataFim, itens);
        dbContext.Conciliacoes.Add(conciliacao);

        var movimentacoes = await CarregarMovimentacoesAsync(conciliacao, contaBancariaId, cancellationToken);
        SugerirMatches(conciliacao, movimentacoes);
        await llmSugestao.SugerirAsync(conciliacao, movimentacoes, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        // Linhas do CSV que não viraram transação são informadas, não descartadas em silêncio (LOG-09).
        return await MapDetalheAsync(conciliacao, cancellationToken) with { LinhasIgnoradas = linhasIgnoradas };
    }

    public const string NomeContaRemovida = "Conta removida";

    /// <summary>R2-BE-37: teto de lançamentos por extrato (memória e tempo da sugestão de vínculos).</summary>
    public const int MaximoLinhasExtrato = 5000;

    public async Task<IReadOnlyCollection<ConciliacaoResumoResponse>> ListarAsync(CancellationToken cancellationToken)
    {
        return await Projetar(dbContext.Conciliacoes.AsNoTracking().Where(c => c.FaturaId == null)
                .OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id)
                .Take(50))
            .ToArrayAsync(cancellationToken);
    }

    /// <summary>
    /// PERF-08 (frontend): paginação e busca no servidor, com o nome da conta bancária na resposta
    /// (a tela baixava tudo e fazia um GET por conta).
    /// </summary>
    public async Task<PagedResult<ConciliacaoResumoResponse>> ListarPaginadoAsync(
        ConciliacaoListQueryRequest query, CancellationToken cancellationToken)
    {
        var consulta = dbContext.Conciliacoes.AsNoTracking().Where(c => c.FaturaId == null);
        if (!string.IsNullOrWhiteSpace(query.Busca))
        {
            var padrao = $"%{query.Busca.Trim().ToLowerInvariant()}%";
            consulta = consulta.Where(c => EF.Functions.Like(c.NomeArquivo.ToLower(), padrao));
        }
        if (query.ContaBancariaId is { } contaId)
            consulta = consulta.Where(c => c.ContaBancariaId == contaId);

        var total = await consulta.CountAsync(cancellationToken);
        var (pagina, tamanho) = PageRequest.Normalizar(query.Page, query.PageSize);
        var itens = await Projetar(consulta
                .OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id)
                .Skip((pagina - 1) * tamanho).Take(tamanho))
            .ToArrayAsync(cancellationToken);
        return PagedResult<ConciliacaoResumoResponse>.Create(itens, pagina, tamanho, total);
    }

    private IQueryable<ConciliacaoResumoResponse> Projetar(IQueryable<Domain.Conciliacao.Conciliacao> consulta) =>
        consulta.Select(c => new ConciliacaoResumoResponse(
            c.Id, c.NomeArquivo, c.Formato.ToString(), c.ContaBancariaId!.Value,
            c.DataInicio, c.DataFim, c.TotalItens, c.ItensConciliados,
            c.Status.ToString(), c.CreatedAtUtc,
            dbContext.ContasBancarias.Where(b => b.Id == c.ContaBancariaId).Select(b => b.Nome).FirstOrDefault() ?? NomeContaRemovida));

    public async Task<ConciliacaoDetalheResponse?> ObterAsync(Guid id, CancellationToken cancellationToken)
    {
        var conciliacao = await dbContext.Conciliacoes
            .Include(c => c.Itens)
            .AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == id && c.FaturaId == null, cancellationToken);
        return conciliacao is null ? null : await MapDetalheAsync(conciliacao, cancellationToken);
    }

    public async Task<bool> ConciliarItemAsync(Guid conciliacaoId, Guid itemId, ConciliarItemRequest request, CancellationToken cancellationToken)
    {
        var conciliacao = await dbContext.Conciliacoes
            .Include(c => c.Itens)
            .SingleOrDefaultAsync(c => c.Id == conciliacaoId && c.FaturaId == null, cancellationToken);
        if (conciliacao is null) return false;

        // Como a tela: conciliar exige escolher a movimentação (sem vínculo não há o que conciliar).
        if (request.MovimentacaoId is not { } movimentacaoId)
            throw ValidationExceptionFactory.Create("MovimentacaoId", MensagemMovimentacaoObrigatoria);
        await ValidarMovimentacaoAsync(conciliacao, itemId, movimentacaoId, cancellationToken);

        conciliacao.ConciliarItem(itemId, request.MovimentacaoId);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (request.MovimentacaoId.HasValue && ViolacaoDeUnicidade.Eh(ex))
        {
            // R2-BE-37: outro item vinculou a mesma movimentação entre a conferência e a gravação.
            throw ValidationExceptionFactory.Create("MovimentacaoId", "A movimentação já está vinculada a outro item do extrato.");
        }

        return true;
    }

    public const string MensagemMovimentacaoObrigatoria =
        "Informe a movimentação a vincular. Sem movimentação correspondente, crie o lançamento ou ignore o item.";

    /// <summary>Janela de datas (em dias, para mais e para menos) da sugestão automática e da lista de candidatos.</summary>
    public const int JanelaDiasCandidatos = 3;

    /// <summary>
    /// Desfaz a conciliação (ou o "ignorar") de um item: volta a Pendente e solta a movimentação.
    /// A movimentação e lançamentos criados pelo item continuam existindo.
    /// </summary>
    public async Task<bool> DesfazerItemAsync(Guid conciliacaoId, Guid itemId, CancellationToken cancellationToken)
    {
        var conciliacao = await dbContext.Conciliacoes
            .Include(c => c.Itens)
            .SingleOrDefaultAsync(c => c.Id == conciliacaoId && c.FaturaId == null, cancellationToken);
        if (conciliacao is null) return false;
        if (conciliacao.Itens.All(i => i.Id != itemId)) return false;

        try
        {
            conciliacao.DesfazerItem(itemId);
        }
        catch (InvalidOperationException ex)
        {
            throw ValidationExceptionFactory.Create("ItemId", ex.Message);
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Movimentações que podem ser vinculadas a um item: mesma conta do extrato, mesmo sentido, data a até
    /// <see cref="JanelaDiasCandidatos"/> dias do item, não canceladas e não vinculadas a outro item.
    /// Ordenadas pela proximidade de valor e data. Usada pela tela ("Escolher movimentação") e pelo MCP.
    /// </summary>
    public async Task<IReadOnlyList<MovimentacaoConciliacaoResponse>?> ListarCandidatosAsync(
        Guid conciliacaoId, Guid itemId, CancellationToken cancellationToken)
    {
        var conciliacao = await dbContext.Conciliacoes.AsNoTracking()
            .Include(c => c.Itens)
            .SingleOrDefaultAsync(c => c.Id == conciliacaoId && c.FaturaId == null, cancellationToken);
        var item = conciliacao?.Itens.SingleOrDefault(i => i.Id == itemId);
        if (conciliacao is null || item is null) return null;

        var tipo = item.Valor < 0 ? TipoMovimentacao.Saida : TipoMovimentacao.Entrada;
        var de = item.Data.AddDays(-JanelaDiasCandidatos);
        var ate = item.Data.AddDays(JanelaDiasCandidatos);
        var ids = await dbContext.MovimentacoesFinanceiras.AsNoTracking()
            .Where(m => m.ContaBancariaId == conciliacao.ContaBancariaId
                && m.Tipo == tipo
                && m.DataMovimentacao >= de && m.DataMovimentacao <= ate
                && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId
                && !dbContext.ItensConciliacao.Any(i => i.MovimentacaoVinculadaId == m.Id && i.Id != itemId))
            .Select(m => m.Id)
            .ToArrayAsync(cancellationToken);

        var resumos = await ResumirMovimentacoesAsync(ids, cancellationToken);
        var valor = Math.Abs(item.Valor);
        return resumos.Values
            .OrderBy(m => Math.Abs(m.Valor - valor))
            .ThenBy(m => Math.Abs(m.Data.DayNumber - item.Data.DayNumber))
            .ThenBy(m => m.Id)
            .ToList();
    }

    public async Task<bool> IgnorarItemAsync(Guid conciliacaoId, Guid itemId, CancellationToken cancellationToken)
    {
        var conciliacao = await dbContext.Conciliacoes
            .Include(c => c.Itens)
            .SingleOrDefaultAsync(c => c.Id == conciliacaoId && c.FaturaId == null, cancellationToken);
        if (conciliacao is null) return false;

        conciliacao.IgnorarItem(itemId);
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// A movimentação vinculada tem de existir no workspace, ser da conta bancária do extrato, não estar
    /// cancelada e não estar vinculada a outro item de conciliação bancária (LOG-08).
    /// </summary>
    private async Task ValidarMovimentacaoAsync(
        Domain.Conciliacao.Conciliacao conciliacao,
        Guid itemId,
        Guid movimentacaoId,
        CancellationToken cancellationToken)
    {
        var movimentacao = await dbContext.MovimentacoesFinanceiras.AsNoTracking()
            .Where(m => m.Id == movimentacaoId)
            .Select(m => new { m.ContaBancariaId, m.StatusMovimentacaoId })
            .SingleOrDefaultAsync(cancellationToken);
        if (movimentacao is null)
            throw ValidationExceptionFactory.Create("MovimentacaoId", "Movimentação não encontrada.");
        if (movimentacao.ContaBancariaId != conciliacao.ContaBancariaId)
            throw ValidationExceptionFactory.Create("MovimentacaoId", "A movimentação não pertence à conta bancária do extrato.");
        if (movimentacao.StatusMovimentacaoId == StatusMovimentacao.CanceladaId)
            throw ValidationExceptionFactory.Create("MovimentacaoId", "A movimentação está cancelada.");

        var jaVinculada = await dbContext.ItensConciliacao.AsNoTracking()
            .AnyAsync(i => i.MovimentacaoVinculadaId == movimentacaoId && i.Id != itemId, cancellationToken);
        if (jaVinculada)
            throw ValidationExceptionFactory.Create("MovimentacaoId", "A movimentação já está vinculada a outro item do extrato.");
    }

    private async Task<IReadOnlyList<MovimentacaoFinanceira>> CarregarMovimentacoesAsync(
        Domain.Conciliacao.Conciliacao conciliacao,
        Guid contaBancariaId,
        CancellationToken cancellationToken)
    {
        return await dbContext.MovimentacoesFinanceiras.AsNoTracking()
            .Where(m => m.ContaBancariaId == contaBancariaId
                && m.DataMovimentacao >= conciliacao.DataInicio.AddDays(-JanelaDiasCandidatos)
                && m.DataMovimentacao <= conciliacao.DataFim.AddDays(JanelaDiasCandidatos)
                && m.StatusMovimentacaoId != StatusMovimentacao.CanceladaId)
            .ToListAsync(cancellationToken);
    }

    internal static void SugerirMatches(
        Domain.Conciliacao.Conciliacao conciliacao,
        IReadOnlyList<MovimentacaoFinanceira> movimentacoes)
    {
        // Atribuicao gulosa pelo maior score: cada movimentacao e sugerida para no maximo um item (LOG-02).
        // R2-BE-37: só pontua movimentações de mesmo valor (até 1 centavo) e direção — o score de
        // qualquer outra é zero. Indexar por centavos evita comparar todo item com toda movimentação.
        var porCentavos = movimentacoes.ToLookup(m => (m.Tipo, Centavos: Centavos(m.Valor)));
        var candidatos = conciliacao.Itens
            .SelectMany(item =>
            {
                var tipo = item.Valor < 0 ? TipoMovimentacao.Saida : TipoMovimentacao.Entrada;
                var centavos = Centavos(Math.Abs(item.Valor));
                return new[] { centavos - 1, centavos, centavos + 1 }
                    .SelectMany(c => porCentavos[(tipo, c)])
                    .Select(mov => (Item: item, Mov: mov, Score: CalcularScore(item, mov)));
            })
            .Where(x => x.Score >= 0.6m)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => Math.Abs(x.Item.Data.DayNumber - x.Mov.DataMovimentacao.DayNumber))
            .ToList();

        var itensAtribuidos = new HashSet<ItemConciliacao>();
        var movimentacoesUsadas = new HashSet<Guid>();
        foreach (var (item, mov, score) in candidatos)
        {
            if (itensAtribuidos.Contains(item) || movimentacoesUsadas.Contains(mov.Id))
                continue;

            item.DefinirSugestao(mov.Id, score);
            itensAtribuidos.Add(item);
            movimentacoesUsadas.Add(mov.Id);
        }
    }

    private static long Centavos(decimal valor) => (long)Math.Floor(valor * 100m);

    private static decimal CalcularScore(ItemConciliacao item, MovimentacaoFinanceira mov)
    {
        // Extrato traz o valor com sinal (debito negativo); a movimentacao guarda o valor positivo e a
        // direcao em Tipo. Direcao incompativel nunca e sugestao.
        var tipoEsperado = item.Valor < 0 ? TipoMovimentacao.Saida : TipoMovimentacao.Entrada;
        if (mov.Tipo != tipoEsperado)
            return 0m;

        var valorExtrato = Math.Abs(item.Valor);
        decimal score = 0;
        if (valorExtrato == mov.Valor) score += 0.5m;
        else if (Math.Abs(valorExtrato - mov.Valor) < 0.01m) score += 0.4m;
        else return 0m;

        var diffDias = Math.Abs(item.Data.DayNumber - mov.DataMovimentacao.DayNumber);
        if (diffDias == 0) score += 0.3m;
        else if (diffDias <= 1) score += 0.2m;
        else if (diffDias <= 3) score += 0.1m;

        if (!string.IsNullOrWhiteSpace(mov.Observacao) && !string.IsNullOrWhiteSpace(item.Descricao))
        {
            var descNorm = item.Descricao.ToUpperInvariant();
            var obsNorm = mov.Observacao.ToUpperInvariant();
            if (descNorm.Contains(obsNorm) || obsNorm.Contains(descNorm))
                score += 0.2m;
        }

        return Math.Min(score, 1.0m);
    }

    internal static IReadOnlyList<TransacaoExtrato> ParseOfx(MemoryStream buffer)
    {
        // Mesmo leitor da importacao de fatura: le bloco a bloco, sem converter SGML em XML (LOG-01).
        var text = OfxTransacoesReader.Decodificar(buffer.ToArray());
        return OfxTransacoesReader.Ler(text)
            .Select(t => new TransacaoExtrato(t.Data, t.Descricao, t.Valor, t.Documento))
            .ToList();
    }

    internal static (IReadOnlyList<TransacaoExtrato> Transacoes, int LinhasIgnoradas) ParseCsv(MemoryStream buffer)
    {
        var lido = ExtratoCsvReader.Ler(buffer.ToArray());
        return (lido.Transacoes.Select(t => new TransacaoExtrato(t.Data, t.Descricao, t.Valor, t.Documento)).ToList(), lido.LinhasIgnoradas);
    }

    private async Task<ConciliacaoDetalheResponse> MapDetalheAsync(Domain.Conciliacao.Conciliacao c, CancellationToken cancellationToken)
    {
        var ids = c.Itens
            .SelectMany(i => new[] { i.SugestaoMovimentacaoId, i.MovimentacaoVinculadaId })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var movimentacoes = await ResumirMovimentacoesAsync(ids, cancellationToken);

        return new ConciliacaoDetalheResponse(
            c.Id, c.NomeArquivo, c.Formato.ToString(), c.ContaBancariaId!.Value,
            c.DataInicio, c.DataFim, c.TotalItens, c.ItensConciliados, c.Status.ToString(),
            c.Itens.Select(i => new ItemConciliacaoResponse(
                i.Id, i.Data, i.Descricao, i.Valor, i.Documento,
                i.StatusItem.ToString(), i.MovimentacaoVinculadaId,
                i.SugestaoMovimentacaoId, i.ScoreSugestao,
                i.SugestaoMovimentacaoId is { } sugerida ? movimentacoes.GetValueOrDefault(sugerida) : null,
                i.MovimentacaoVinculadaId is { } vinculada ? movimentacoes.GetValueOrDefault(vinculada) : null)).ToArray());
    }

    /// <summary>
    /// UX-W-22: dados das movimentações sugeridas e vinculadas numa consulta só (sem N+1). A descrição
    /// é a observação da movimentação ou, sem ela, a descrição da conta a pagar/receber de origem.
    /// </summary>
    private async Task<Dictionary<Guid, MovimentacaoConciliacaoResponse>> ResumirMovimentacoesAsync(
        Guid[] ids, CancellationToken cancellationToken)
    {
        if (ids.Length == 0) return [];

        var linhas = await (
            from m in dbContext.MovimentacoesFinanceiras.AsNoTracking()
            join s in dbContext.StatusMovimentacoes.AsNoTracking() on m.StatusMovimentacaoId equals s.Id
            where ids.Contains(m.Id)
            select new
            {
                m.Id,
                m.DataMovimentacao,
                m.Valor,
                m.Tipo,
                m.Observacao,
                DescricaoContaPagar = dbContext.ContasPagar.Where(cp => cp.Id == m.ContaPagarId).Select(cp => cp.Descricao).FirstOrDefault(),
                DescricaoContaReceber = dbContext.ContasReceber.Where(cr => cr.Id == m.ContaReceberId).Select(cr => cr.Descricao).FirstOrDefault(),
                s.Codigo,
                s.Nome
            })
            .ToListAsync(cancellationToken);

        return linhas.ToDictionary(
            x => x.Id,
            x => new MovimentacaoConciliacaoResponse(
                x.Id, x.DataMovimentacao, x.Valor, x.Tipo.ToString(),
                !string.IsNullOrWhiteSpace(x.Observacao) ? x.Observacao : x.DescricaoContaPagar ?? x.DescricaoContaReceber,
                x.Codigo, x.Nome));
    }

    internal sealed record TransacaoExtrato(DateOnly Data, string Descricao, decimal Valor, string? Documento);
}
