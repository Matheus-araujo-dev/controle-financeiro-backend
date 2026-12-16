using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Cadastros.Pessoas;

/// <summary>Resultado de usar um nome como pessoa: a pessoa reaproveitada ou a avulsa criada.</summary>
public sealed record PessoaAvulsaResultado(Guid Id, string Nome, StatusPessoa Status, bool Criada);

/// <summary>Vínculos de uma pessoa que a mesclagem move para outra.</summary>
public sealed record ContagemVinculosPessoa(
    int ContasPagar,
    int ContasReceber,
    int Participacoes,
    int Recorrencias,
    int Planos,
    int ComprasPlanejadas,
    int ItensWhatsapp,
    int CategoriasMembroPadrao,
    int CartoesPadrao,
    int ItensConciliacao,
    int MemoriasEstabelecimento,
    int ChavesPix,
    int ContasBancarias = 0,
    int ReembolsosRecorrentes = 0)
{
    public int Total => ContasPagar + ContasReceber + Participacoes + Recorrencias + Planos + ComprasPlanejadas +
                        ItensWhatsapp + CategoriasMembroPadrao + CartoesPadrao + ItensConciliacao +
                        MemoriasEstabelecimento + ChavesPix + ContasBancarias + ReembolsosRecorrentes;

    /// <summary>Texto curto ("3 conta(s) a pagar, 1 recorrência(s)") para resumo e confirmação.</summary>
    public string Descrever()
    {
        var partes = new List<string>();
        void Add(int n, string rotulo)
        {
            if (n > 0) partes.Add($"{n} {rotulo}");
        }

        Add(ContasPagar, "conta(s) a pagar");
        Add(ContasReceber, "conta(s) a receber");
        Add(Participacoes, "participação(ões) em contas divididas");
        Add(Recorrencias, "recorrência(s)");
        Add(Planos, "plano(s)");
        Add(ComprasPlanejadas, "compra(s) planejada(s)");
        Add(ItensWhatsapp, "item(ns) de importação do WhatsApp");
        Add(CategoriasMembroPadrao, "categoria(s) com membro padrão");
        Add(CartoesPadrao, "cartão(ões) com padrão");
        Add(ItensConciliacao, "item(ns) de conciliação");
        Add(MemoriasEstabelecimento, "memória(s) de estabelecimento");
        Add(ChavesPix, "chave(s) Pix");
        Add(ContasBancarias, "conta(s) bancária(s) com responsável");
        Add(ReembolsosRecorrentes, "reembolso(s) recorrente(s)");
        return partes.Count == 0 ? "nenhum vínculo" : string.Join(", ", partes);
    }
}

/// <summary>
/// Mesclagem no banco (Infrastructure): conta e troca, registro a registro, as referências da origem
/// pela do destino — mudanças rastreadas, então entram na auditoria com a origem da operação.
/// </summary>
public interface IMesclagemPessoas
{
    Task<ContagemVinculosPessoa> ContarAsync(Guid pessoaId, CancellationToken cancellationToken);

    /// <summary>
    /// Prévia da junção: referências por tabela/coluna e conflitos (o que é descartado e o que
    /// impede a junção). A mesma análise é usada na execução, então prévia e resultado batem.
    /// </summary>
    Task<AnaliseMesclagemPessoa> AnalisarAsync(Guid origemId, Guid destinoId, CancellationToken cancellationToken);

    /// <summary>
    /// Move os vínculos (inclusive de registros na lixeira) sem mexer em valor, vencimento, status,
    /// fatura ou descrição; contas em fatura fechada ou mês fechado mudam só de pessoa. Não grava.
    /// </summary>
    Task MoverVinculosAsync(Guid origemId, Guid destinoId, CancellationToken cancellationToken);

    /// <summary>Referências à pessoa que ainda existem (inclusive na lixeira). Zero depois da junção.</summary>
    Task<int> ContarReferenciasRestantesAsync(Guid pessoaId, CancellationToken cancellationToken);

    /// <summary>Registra "Junção de cadastro duplicado" na auditoria (gravado no próximo SaveChanges).</summary>
    void RegistrarAuditoriaJuncao(Pessoa origem, Pessoa destino, AnaliseMesclagemPessoa analise);

    /// <summary>Abre a janela em que trocar só a pessoa de conta de mês fechado é aceito (ver AppDbContext).</summary>
    IDisposable PermitirReatribuicaoEmMesFechado();
}

/// <summary>Quantas linhas de uma tabela/coluna apontam para a pessoa.</summary>
public sealed record ReferenciaPessoaEncontrada(string Tabela, string Campo, string Rotulo, int Quantidade);

/// <summary>Conflito da junção: Bloqueia impede a execução; os demais são resolvidos mantendo o destino.</summary>
public sealed record ConflitoMesclagemPessoa(string Tipo, string Descricao, bool Bloqueia);

public sealed record AnaliseMesclagemPessoa(
    ContagemVinculosPessoa Contagem,
    IReadOnlyList<ReferenciaPessoaEncontrada> Referencias,
    IReadOnlyList<ConflitoMesclagemPessoa> Conflitos);

/// <summary>
/// Pessoas avulsas: criação/reaproveitamento por nome (lançamentos pela tela, MCP e importação de
/// fatura), promoção a cadastrada, mesclagem numa pessoa existente, sugestão de promoção e revisão
/// de pessoas sem uso para arquivar.
/// </summary>
public sealed class PessoaAvulsaAppService(
    IAppDbContext db,
    IMesclagemPessoas mesclagem,
    PessoaAppService pessoas,
    IAtomicOperation atomico,
    IClock clock)
{
    public const int ContasParaSugerir = 3;
    public const int JanelaSugestaoDias = 90;
    public const int MesesSemUsoParaArquivar = 12;

    /// <summary>
    /// Usa um nome como pessoa: reaproveita a pessoa ativa de mesmo nome normalizado (cadastrada
    /// primeiro, depois avulsa) ou cria uma avulsa. Nunca cria cadastrada. Grava.
    /// </summary>
    public async Task<PessoaAvulsaResultado> ObterOuCriarAsync(
        string nome,
        bool comoPagador,
        bool comoRecebedor,
        TipoPessoa tipoPessoa,
        string? observacao,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(nome))
            throw ValidationExceptionFactory.Create("Nome", "Informe o nome da pessoa.");

        var normalizado = Pessoa.NormalizarNome(nome);
        var candidatas = await db.Pessoas
            .Where(p => p.Status != StatusPessoa.Arquivada)
            .ToListAsync(cancellationToken);
        var existente = candidatas
            .Where(p => Pessoa.NormalizarNome(p.Nome) == normalizado)
            .OrderBy(p => p.Status == StatusPessoa.Cadastrada ? 0 : 1)
            .ThenBy(p => p.CreatedAtUtc)
            .FirstOrDefault();

        if (existente is not null)
        {
            if (existente.EhAvulsa && !PapelAtendido(existente, comoPagador, comoRecebedor))
            {
                existente.GarantirPapelAvulsa(comoPagador, comoRecebedor);
                await db.SaveChangesAsync(cancellationToken);
            }

            return new PessoaAvulsaResultado(existente.Id, existente.Nome, existente.Status, false);
        }

        Pessoa avulsa;
        try
        {
            avulsa = Pessoa.CriarAvulsa(
                string.Join(' ', nome.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                tipoPessoa, comoPagador, comoRecebedor || !comoPagador, observacao);
        }
        catch (ArgumentException ex)
        {
            throw ValidationExceptionFactory.Create("Nome", ex.Message);
        }

        db.Pessoas.Add(avulsa);
        await db.SaveChangesAsync(cancellationToken);
        return new PessoaAvulsaResultado(avulsa.Id, avulsa.Nome, avulsa.Status, true);
    }

    public async Task<PessoaAvulsaResponse> UsarAsync(UsarPessoaAvulsaRequest request, CancellationToken cancellationToken)
    {
        var tipo = request.TipoPessoa == PessoaTipo.Fisica
            ? TipoPessoa.Fisica
            : request.TipoPessoa == PessoaTipo.Juridica || request.ComoRecebedor ? TipoPessoa.Juridica : TipoPessoa.Fisica;
        var r = await ObterOuCriarAsync(request.Nome, request.ComoPagador, request.ComoRecebedor, tipo, null, cancellationToken);
        return new PessoaAvulsaResponse(r.Id, r.Nome, MapearStatus(r.Status), r.Criada);
    }

    /// <summary>Avulsa reaproveitada em outro tipo de lançamento passa a aceitar o papel. Grava.</summary>
    public async Task GarantirPapelAsync(Guid id, bool comoPagador, bool comoRecebedor, CancellationToken cancellationToken)
    {
        var pessoa = await db.Pessoas.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (pessoa is { EhAvulsa: true } && !PapelAtendido(pessoa, comoPagador, comoRecebedor))
        {
            pessoa.GarantirPapelAvulsa(comoPagador, comoRecebedor);
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private static bool PapelAtendido(Pessoa p, bool comoPagador, bool comoRecebedor) =>
        (!comoPagador || p.EhPagador) && (!comoRecebedor || p.EhRecebedor);

    /// <summary>Avulsa → Cadastrada (mesmo id: nenhum vínculo se perde). Já cadastrada: sem efeito.</summary>
    public async Task<PessoaDetalheResponse?> PromoverAsync(Guid id, CancellationToken cancellationToken)
    {
        var pessoa = await db.Pessoas.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (pessoa is null)
            return null;
        if (pessoa.Status == StatusPessoa.Arquivada)
            throw ValidationExceptionFactory.Create("PessoaId",
                $"A pessoa '{pessoa.Nome}' está arquivada; reative-a em vez de promover.");

        if (pessoa.EhAvulsa)
        {
            pessoa.Promover();
            await db.SaveChangesAsync(cancellationToken);
        }

        return await pessoas.ObterPorIdAsync(id, cancellationToken);
    }

    /// <summary>Promove as avulsas entre os ids (usado ao criar recorrência). Não grava; devolve os nomes.</summary>
    public static async Task<IReadOnlyList<string>> PromoverParaRecorrenciaAsync(
        IAppDbContext db, IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var lista = ids.Where(x => x.HasValue && x.Value != Guid.Empty).Select(x => x!.Value).Distinct().ToList();
        if (lista.Count == 0)
            return [];

        var avulsas = await db.Pessoas
            .Where(p => lista.Contains(p.Id) && p.Status == StatusPessoa.Avulsa)
            .ToListAsync(cancellationToken);
        foreach (var avulsa in avulsas)
            avulsa.Promover();
        return avulsas.Select(a => a.Nome).ToList();
    }

    public Task<MesclagemPessoaResponse?> SimularMesclagemAsync(Guid origemId, Guid destinoId, CancellationToken cancellationToken) =>
        MesclarOuSimularAsync(origemId, destinoId, simular: true, cancellationToken);

    public Task<MesclagemPessoaResponse?> MesclarAsync(Guid origemId, Guid destinoId, CancellationToken cancellationToken) =>
        MesclarOuSimularAsync(origemId, destinoId, simular: false, cancellationToken);

    /// <summary>
    /// Junta a origem (avulsa, cadastrada ou arquivada — o cadastro duplicado) na pessoa de destino,
    /// numa única transação: move contas a pagar/receber (inclusive em fatura fechada e mês fechado,
    /// só trocando a pessoa), participações, recorrências e reembolsos recorrentes, planos, compras
    /// planejadas, itens do WhatsApp, padrões de categoria/cartão, responsável de conta bancária,
    /// conciliações, memória de estabelecimento e chaves Pix (duplicada: fica a do destino). Registra
    /// "Junção de cadastro duplicado" na auditoria e manda a origem para a lixeira, sem referências.
    /// Com conflito que bloqueia, recusa (na prévia, só lista). Retorna null se a origem não existir.
    /// </summary>
    private async Task<MesclagemPessoaResponse?> MesclarOuSimularAsync(
        Guid origemId, Guid destinoId, bool simular, CancellationToken cancellationToken)
    {
        var origem = await db.Pessoas.SingleOrDefaultAsync(x => x.Id == origemId, cancellationToken);
        if (origem is null)
            return null;

        if (destinoId == Guid.Empty || destinoId == origemId)
            throw ValidationExceptionFactory.Create("DestinoId", "Escolha outra pessoa como destino da mesclagem.");

        var destino = await db.Pessoas.SingleOrDefaultAsync(x => x.Id == destinoId, cancellationToken)
            ?? throw ValidationExceptionFactory.Create("DestinoId", "Pessoa de destino não encontrada.");

        if (destino.Status == StatusPessoa.Arquivada)
            throw ValidationExceptionFactory.Create("DestinoId",
                $"A pessoa '{destino.Nome}' está arquivada; reative-a antes de mesclar.");

        var origemStatus = origem.Status;
        var analise = await mesclagem.AnalisarAsync(origemId, destinoId, cancellationToken);

        if (!simular)
        {
            var bloqueio = analise.Conflitos.FirstOrDefault(c => c.Bloqueia);
            if (bloqueio is not null)
                throw ValidationExceptionFactory.Create("DestinoId", bloqueio.Descricao);

            await atomico.ExecutarAsync(async () =>
            {
                using (mesclagem.PermitirReatribuicaoEmMesFechado())
                {
                    await mesclagem.MoverVinculosAsync(origemId, destinoId, cancellationToken);
                    // O destino passa a aceitar os papéis da origem; origem cadastrada promove destino avulso.
                    if (destino.EhAvulsa)
                    {
                        destino.GarantirPapelAvulsa(origem.EhPagador, origem.EhRecebedor);
                        if (origem.Status == StatusPessoa.Cadastrada)
                            destino.Promover();
                    }
                    else if ((origem.EhPagador && !destino.EhPagador) || (origem.EhRecebedor && !destino.EhRecebedor))
                    {
                        destino.AssumirPapeis(origem.EhPagador, origem.EhRecebedor);
                    }

                    mesclagem.RegistrarAuditoriaJuncao(origem, destino, analise);
                    await db.SaveChangesAsync(cancellationToken);
                }

                await pessoas.ExcluirComDetalheAsync(origemId, cancellationToken);
                var restantes = await mesclagem.ContarReferenciasRestantesAsync(origemId, cancellationToken);
                if (restantes > 0)
                    throw new InvalidOperationException(
                        $"A junção deixou {restantes} referência(s) à pessoa de origem; nada foi gravado.");
                return true;
            }, cancellationToken);
        }

        var c = analise.Contagem;
        return new MesclagemPessoaResponse(
            origem.Id, origem.Nome, destino.Id, destino.Nome, simular,
            c.ContasPagar, c.ContasReceber, c.Participacoes, c.Recorrencias,
            c.Planos, c.ComprasPlanejadas, c.ItensWhatsapp, c.CategoriasMembroPadrao,
            c.CartoesPadrao, c.ItensConciliacao, c.MemoriasEstabelecimento, c.ChavesPix,
            c.Total)
        {
            ContasBancarias = c.ContasBancarias,
            ReembolsosRecorrentes = c.ReembolsosRecorrentes,
            OrigemStatus = MapearStatus(origemStatus),
            Referencias = analise.Referencias
                .Select(r => new ReferenciaPessoaResponse(r.Tabela, r.Campo, r.Rotulo, r.Quantidade)).ToList(),
            Conflitos = analise.Conflitos
                .Select(x => new ConflitoMesclagemPessoaResponse(x.Tipo, x.Descricao, x.Bloqueia)).ToList()
        };
    }

    /// <summary>
    /// Regra da sugestão de promover: 3+ contas nos últimos 90 dias. Depois de dispensada, só volta
    /// quando AMBOS acontecerem: 90 dias desde a dispensa e 3 contas a mais que na dispensa.
    /// </summary>
    public static bool DeveSugerirPromocao(
        int contasUltimos90Dias, int totalContas, DateTime? dispensadaEmUtc, int? contasNaDispensa, DateTime agoraUtc)
    {
        if (dispensadaEmUtc is not { } dispensada)
            return contasUltimos90Dias >= ContasParaSugerir;

        return agoraUtc >= dispensada.AddDays(JanelaSugestaoDias)
               && totalContas >= (contasNaDispensa ?? 0) + ContasParaSugerir;
    }

    public async Task<IReadOnlyList<SugestaoPromocaoPessoaResponse>> ListarSugestoesPromocaoAsync(CancellationToken cancellationToken)
    {
        var avulsas = await db.Pessoas.AsNoTracking()
            .Where(p => p.Status == StatusPessoa.Avulsa)
            .Select(p => new { p.Id, p.Nome, p.SugestaoPromocaoDispensadaEmUtc, p.ContasNaDispensaSugestao })
            .ToListAsync(cancellationToken);
        if (avulsas.Count == 0)
            return [];

        var ids = avulsas.Select(a => a.Id).ToList();
        var usos = await UsosAsync(ids, cancellationToken);
        var agora = clock.UtcNow;
        var limite = agora.AddDays(-JanelaSugestaoDias);

        return avulsas
            .Select(a =>
            {
                var datas = usos.TryGetValue(a.Id, out var d) ? d : [];
                var recentes = datas.Count(x => x >= limite);
                return new { a, recentes, total = datas.Count };
            })
            .Where(x => DeveSugerirPromocao(x.recentes, x.total, x.a.SugestaoPromocaoDispensadaEmUtc, x.a.ContasNaDispensaSugestao, agora))
            .OrderByDescending(x => x.recentes).ThenBy(x => x.a.Nome)
            .Select(x => new SugestaoPromocaoPessoaResponse(x.a.Id, x.a.Nome, x.recentes, x.total))
            .ToList();
    }

    /// <summary>Dispensa a sugestão: guarda a data e a quantidade de contas no momento.</summary>
    public async Task<bool> DispensarSugestaoAsync(Guid id, CancellationToken cancellationToken)
    {
        var pessoa = await db.Pessoas.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (pessoa is null)
            return false;
        if (!pessoa.EhAvulsa)
            throw ValidationExceptionFactory.Create("PessoaId", "Só há sugestão de promoção para pessoa avulsa.");

        var usos = await UsosAsync([id], cancellationToken);
        pessoa.DispensarSugestaoPromocao(clock.UtcNow, usos.TryGetValue(id, out var d) ? d.Count : 0);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Pessoas que podem ser arquivadas: não arquivadas, sem conta nos últimos 12 meses (nem com
    /// vencimento futuro), sem recorrência ativa, sem chave Pix e que não são membro da família.
    /// </summary>
    public async Task<IReadOnlyList<PessoaInativaCandidataResponse>> ListarCandidatasArquivamentoAsync(CancellationToken cancellationToken)
    {
        var hoje = DateOnly.FromDateTime(clock.UtcNow);
        var limite = hoje.AddMonths(-MesesSemUsoParaArquivar);

        var pessoasBase = await db.Pessoas.AsNoTracking()
            .Where(p => p.Status != StatusPessoa.Arquivada)
            .Where(p => !(p.Status == StatusPessoa.Cadastrada && p.EhPagador && p.EhRecebedor))
            .Where(p => !p.ChavesPix.Any())
            .Select(p => new { p.Id, p.Nome, p.Status })
            .ToListAsync(cancellationToken);
        if (pessoasBase.Count == 0)
            return [];

        var ids = pessoasBase.Select(p => p.Id).ToList();
        var datas = new Dictionary<Guid, List<(DateOnly Emissao, DateOnly Vencimento)>>();
        void Registrar(Guid? id, DateOnly emissao, DateOnly vencimento)
        {
            if (id is not { } v) return;
            if (!datas.TryGetValue(v, out var l)) datas[v] = l = [];
            l.Add((emissao, vencimento));
        }

        foreach (var c in await db.ContasPagar.AsNoTracking()
                     .Where(c => ids.Contains(c.RecebedorId) || (c.PagadorId != null && ids.Contains(c.PagadorId.Value)))
                     .Select(c => new { c.RecebedorId, c.PagadorId, c.DataEmissao, c.DataVencimento })
                     .ToListAsync(cancellationToken))
        {
            Registrar(c.RecebedorId, c.DataEmissao, c.DataVencimento);
            if (c.PagadorId != c.RecebedorId) Registrar(c.PagadorId, c.DataEmissao, c.DataVencimento);
        }

        foreach (var c in await db.ContasReceber.AsNoTracking()
                     .Where(c => ids.Contains(c.PagadorId) || (c.RecebedorId != null && ids.Contains(c.RecebedorId.Value)))
                     .Select(c => new { c.RecebedorId, c.PagadorId, c.DataEmissao, c.DataVencimento })
                     .ToListAsync(cancellationToken))
        {
            Registrar(c.PagadorId, c.DataEmissao, c.DataVencimento);
            if (c.PagadorId != c.RecebedorId) Registrar(c.RecebedorId, c.DataEmissao, c.DataVencimento);
        }

        var templatesAtivos = await db.RegrasRecorrencia.AsNoTracking()
            .Where(r => r.Ativa)
            .Select(r => r.TemplateJson)
            .ToListAsync(cancellationToken);

        return pessoasBase
            .Where(p =>
            {
                var usos = datas.TryGetValue(p.Id, out var l) ? l : [];
                if (usos.Any(u => u.Emissao >= limite || u.Vencimento >= limite))
                    return false;
                var idTexto = p.Id.ToString();
                return !templatesAtivos.Any(t => t.Contains(idTexto, StringComparison.OrdinalIgnoreCase));
            })
            .Select(p =>
            {
                var usos = datas.TryGetValue(p.Id, out var l) ? l : [];
                return new PessoaInativaCandidataResponse(
                    p.Id, p.Nome, MapearStatus(p.Status),
                    usos.Count == 0 ? null : usos.Max(u => u.Emissao),
                    usos.Count);
            })
            .OrderBy(p => p.Nome)
            .ToList();
    }

    /// <summary>Datas de criação das contas (a pagar e a receber) em que cada pessoa aparece.</summary>
    private async Task<Dictionary<Guid, List<DateTime>>> UsosAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var resultado = new Dictionary<Guid, List<DateTime>>();
        void Registrar(Guid? id, DateTime criadaEm)
        {
            if (id is not { } v || !ids.Contains(v)) return;
            if (!resultado.TryGetValue(v, out var l)) resultado[v] = l = [];
            l.Add(criadaEm);
        }

        foreach (var c in await db.ContasPagar.AsNoTracking()
                     .Where(c => ids.Contains(c.RecebedorId) || (c.PagadorId != null && ids.Contains(c.PagadorId.Value)))
                     .Select(c => new { c.RecebedorId, c.PagadorId, c.CreatedAtUtc })
                     .ToListAsync(cancellationToken))
        {
            Registrar(c.RecebedorId, c.CreatedAtUtc);
            if (c.PagadorId != c.RecebedorId) Registrar(c.PagadorId, c.CreatedAtUtc);
        }

        foreach (var c in await db.ContasReceber.AsNoTracking()
                     .Where(c => ids.Contains(c.PagadorId) || (c.RecebedorId != null && ids.Contains(c.RecebedorId.Value)))
                     .Select(c => new { c.RecebedorId, c.PagadorId, c.CreatedAtUtc })
                     .ToListAsync(cancellationToken))
        {
            Registrar(c.PagadorId, c.CreatedAtUtc);
            if (c.PagadorId != c.RecebedorId) Registrar(c.RecebedorId, c.CreatedAtUtc);
        }

        return resultado;
    }

    public static PessoaStatus MapearStatus(StatusPessoa status) => status switch
    {
        StatusPessoa.Avulsa => PessoaStatus.Avulsa,
        StatusPessoa.Arquivada => PessoaStatus.Arquivada,
        _ => PessoaStatus.Cadastrada
    };

    public static StatusPessoa MapearStatus(PessoaStatus status) => status switch
    {
        PessoaStatus.Avulsa => StatusPessoa.Avulsa,
        PessoaStatus.Arquivada => StatusPessoa.Arquivada,
        PessoaStatus.Cadastrada => StatusPessoa.Cadastrada,
        _ => throw ValidationExceptionFactory.Create("Status", "Situação de pessoa inválida.")
    };

    private static string Rotulo(StatusPessoa status) => status switch
    {
        StatusPessoa.Avulsa => "avulsa",
        StatusPessoa.Arquivada => "arquivada",
        _ => "cadastrada"
    };
}
