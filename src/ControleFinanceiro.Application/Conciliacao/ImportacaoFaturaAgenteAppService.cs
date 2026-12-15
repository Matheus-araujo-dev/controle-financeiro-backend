using System.Security.Cryptography;
using System.Text;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>
/// Opções por item informadas pelo usuário/agente na importação, espelhando a tela de revisão:
/// quando presentes, sobrepõem sugestão da IA, memória do estabelecimento e padrões da conversa.
/// </summary>
public sealed record OpcoesItemFaturaAgente(
    Guid? RecebedorId = null,
    Guid? PagadorId = null,
    IReadOnlyList<RateioRequest>? Rateios = null,
    RecorrenciaConfigRequest? Recorrencia = null,
    ReembolsoFaturaConfig? Reembolso = null,
    bool? Aprender = null,
    IReadOnlyList<string>? CamposParaAprender = null,
    string? Descricao = null,
    string? Observacao = null,
    IReadOnlyList<Guid>? PagadoresAdicionaisIds = null,
    IReadOnlyList<decimal>? ValoresPorPagador = null,
    ModoDivisaoConta? ModoDivisao = null);

public sealed record ItemFaturaAgente(CsvFaturaItem Item, string Chave, bool ImportarMesmoSeDuplicata = false,
    OpcoesItemFaturaAgente? Opcoes = null);

public sealed record SugestaoPreviaFaturaAgente(string? Descricao, string? Categoria, string? Recebedor,
    string? Pagador, double Confianca, string Origem,
    bool BaixaConfianca = false, string? MotivoBaixaConfianca = null,
    string? CategoriaSugeridaNova = null, string? RecebedorSugeridoNovo = null);

public sealed record PreviaItemFaturaAgente(CsvFaturaItem Item, string Chave, bool JaImportado, bool PossivelDuplicata,
    PreferenciasFaturaResponse? Preferencias, SugestaoPreviaFaturaAgente? Sugestao = null);

public sealed record PreviaFaturaAgente(Guid? FaturaId, DateOnly Vencimento, bool FaturaSeraCriada, string? StatusFatura,
    IReadOnlyList<PreviaItemFaturaAgente> Itens);

public sealed record ConfirmacaoFaturaAgente(Guid FaturaId, Guid ConciliacaoId, int Criadas, int Duplicadas, int PossivelmenteDuplicadas,
    int EmFaturaFechada, IReadOnlyList<string> Erros);

public sealed record AberturaArquivoAgente(ResultadoAberturaRevisao Abertura, ConciliacaoFaturaResponse? Sessao);

/// <summary>
/// Ferramentas do agente sobre o fluxo único de importação: os itens informados (ou o arquivo anexado)
/// abrem a mesma revisão da tela, e a confirmação cria as contas pelo mesmo lote — com parcelas
/// futuras, memória do estabelecimento, pagador e bloqueio de fatura fechada num lugar só.
/// </summary>
public sealed class ImportacaoFaturaAgenteAppService(
    IAppDbContext db,
    AberturaRevisaoFaturaAppService abertura,
    ConciliacaoFaturaAppService conciliacao,
    ConciliacaoFaturaLoteAppService lote,
    MemoriaEstabelecimentoAppService memoria,
    ImportacaoFaturaAppService importacao,
    ConciliacaoSugestaoService sugestaoIa)
{
    /// <summary>Prévia sem gravar nada: o que já foi importado, o que parece duplicado e o que a memória sugere.</summary>
    public async Task<PreviaFaturaAgente> PreverAsync(Guid cartaoId, DateOnly vencimento, IReadOnlyList<ItemFaturaAgente> itens, CancellationToken ct)
    {
        var cartao = await db.Cartoes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == cartaoId, ct) ?? throw Erro("Cartão não encontrado.");
        var competencia = FaturaCartaoCompetencia.CalcularPorDataVencimento(vencimento, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura).Competencia;
        var fatura = await db.FaturasCartao.AsNoTracking().SingleOrDefaultAsync(x => x.CartaoId == cartaoId && x.Competencia == competencia, ct);
        var vencimentoFatura = fatura?.DataVencimento ?? vencimento;

        var chaves = itens.Select(x => $"{cartaoId}|{x.Chave}").ToArray();
        var importadas = (await db.ContasPagar.AsNoTracking()
            .Where(x => x.CartaoId == cartaoId && x.ChaveSerieImportacaoCartao != null && chaves.Contains(x.ChaveSerieImportacaoCartao))
            .Select(x => x.ChaveSerieImportacaoCartao!).ToListAsync(ct)).ToHashSet();

        var contas = await db.ContasPagar.AsNoTracking()
            .Where(x => x.CartaoId == cartaoId && x.DataVencimento == vencimentoFatura && x.StatusContaId != StatusConta.CanceladaId)
            .Select(x => new CompraComparavel(x.Id, x.DataCompra ?? x.DataEmissao, x.Descricao, x.ValorLiquido, x.NumeroParcela, x.QuantidadeParcelas))
            .ToListAsync(ct);
        var preferencias = await memoria.ConsultarAsync(cartaoId, itens.Select(x => x.Item.Descricao), ct);

        var basePrevia = itens.Select(x =>
        {
            var jaImportado = importadas.Contains($"{cartaoId}|{x.Chave}");
            var possivel = !jaImportado && FaturaMatching.Encontrar(
                new(Guid.Empty, x.Item.DataTransacao, x.Item.Descricao, x.Item.Valor, x.Item.NumeroParcela, x.Item.QuantidadeParcelas), contas, null)
                .Any(c => c.CorrespondenciaClara);
            return new PreviaItemFaturaAgente(x.Item, x.Chave, jaImportado, possivel,
                preferencias.GetValueOrDefault(EstabelecimentoKey.Normalizar(x.Item.Descricao)));
        }).ToArray();

        // Mesma categorização da tela, item a item: TODOS os itens vão para a IA configurada
        // (que pode ser o Muse, via fila), com a memória/histórico incluídos no prompt dela.
        // A prévia não grava nada.
        var transitorios = basePrevia.Where(x => !x.JaImportado)
            .Select(x => (Previa: x, Item: ItemConciliacao.CriarFatura(
                x.Item.DataTransacao, x.Item.Descricao, x.Item.Valor, x.Chave,
                x.Item.NumeroParcela, x.Item.QuantidadeParcelas)))
            .ToArray();
        var sugestoesIa = transitorios.Length == 0
            ? new Dictionary<Guid, SugestaoItemConciliacaoResponse>()
            : (await sugestaoIa.SugerirParaItensAsync(cartaoId, transitorios.Select(x => x.Item).ToArray(), ct))
                .Sugestoes.ToDictionary(x => x.ItemId);
        var sugestaoPorChave = transitorios
            .Where(x => sugestoesIa.ContainsKey(x.Item.Id))
            .ToDictionary(x => x.Previa.Chave, x => sugestoesIa[x.Item.Id]);

        var idsPessoas = basePrevia.SelectMany(x => new[] { x.Preferencias?.PagadorId, x.Preferencias?.RecebedorId })
            .Concat(sugestoesIa.Values.SelectMany(x => new[] { x.PagadorId, x.RecebedorId }))
            .OfType<Guid>().Distinct().ToArray();
        var nomesPessoas = idsPessoas.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.Pessoas.AsNoTracking().Where(x => idsPessoas.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Nome, ct);
        var idsCategorias = basePrevia.SelectMany(x => x.Preferencias?.Rateios?.Select(r => (Guid?)r.ContaGerencialId) ?? [])
            .Concat(sugestoesIa.Values.Select(x => x.ContaGerencialId))
            .OfType<Guid>().Distinct().ToArray();
        var nomesCategorias = idsCategorias.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.ContasGerenciais.AsNoTracking().Where(x => idsCategorias.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Descricao, ct);

        string? NomePessoa(Guid? id) => id is { } v ? nomesPessoas.GetValueOrDefault(v) : null;
        string? NomeCategoria(Guid? id) => id is { } v ? nomesCategorias.GetValueOrDefault(v) : null;

        var previa = basePrevia.Select(x =>
        {
            // A decisão é da IA (que já viu a memória no prompt); a memória só aparece se a IA
            // não sugerir nada aproveitável (falha/expiração da LLM).
            if (sugestaoPorChave.TryGetValue(x.Chave, out var ia)
                && (ia.Confianca >= ConciliacaoFaturaAppService.ConfiancaMinimaSugestao || ia.BaixaConfianca))
                return x with
                {
                    Sugestao = new SugestaoPreviaFaturaAgente(ia.Descricao, NomeCategoria(ia.ContaGerencialId),
                        NomePessoa(ia.RecebedorId), NomePessoa(ia.PagadorId), ia.Confianca, ia.Origem,
                        ia.BaixaConfianca, ia.MotivoBaixaConfianca, ia.CategoriaSugeridaNova, ia.RecebedorSugeridoNovo)
                };
            if (x.Preferencias is { } pref)
                return x with
                {
                    Sugestao = new SugestaoPreviaFaturaAgente(pref.Descricao,
                        NomeCategoria(pref.Rateios?.FirstOrDefault()?.ContaGerencialId),
                        NomePessoa(pref.RecebedorId), NomePessoa(pref.PagadorId),
                        pref.Confianca ?? 0, pref.Origem ?? OrigemSugestaoFatura.Memoria)
                };
            return x;
        }).ToArray();

        return new PreviaFaturaAgente(fatura?.Id, vencimentoFatura, fatura is null, fatura?.Status.ToString(), previa);
    }

    /// <summary>
    /// Abre (ou reabre) a revisão com os itens informados e cria as contas dos que são novos. Itens que
    /// batem com uma compra já lançada só entram com <see cref="ItemFaturaAgente.ImportarMesmoSeDuplicata"/>;
    /// os demais ficam pendentes na revisão, para o usuário decidir na tela.
    /// </summary>
    public async Task<ConfirmacaoFaturaAgente> ConfirmarAsync(Guid cartaoId, DateOnly vencimento, IReadOnlyList<ItemFaturaAgente> itens,
        Guid? recebedorPadraoId, Guid? contaGerencialPadraoId, Guid? pagadorId, CancellationToken ct)
    {
        if (itens.Count == 0) throw Erro("Nenhum item para importar.");
        var cartao = await db.Cartoes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == cartaoId, ct) ?? throw Erro("Cartão não encontrado.");
        var formaPagamentoId = await InferirFormaPagamentoAsync(cartaoId, ct);

        var leitura = new CsvFaturaParser.ParseResult(itens.Select(x => x.Item with { DataVencimentoFatura = vencimento }).ToArray(), null);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"agente|{cartaoId:N}|{vencimento:yyyyMMdd}|{string.Join('|', itens.Select(x => x.Chave).Order(StringComparer.Ordinal))}")));
        var aberta = await abertura.AbrirAsync(
            new PedidoAberturaRevisao($"fatura-{vencimento:yyyy-MM-dd}-agente.csv", hash, FormatoArquivo.Csv, leitura, cartaoId), ct);
        var (faturaId, sessaoId) = (aberta.FaturaId!.Value, aberta.ConciliacaoId!.Value);

        var sessao = await conciliacao.ObterAsync(faturaId, sessaoId, ct) ?? throw Erro("Revisão não encontrada.");
        var porChave = await db.ItensConciliacao.AsNoTracking().Where(x => x.ConciliacaoId == sessaoId && x.ChaveOrigem != null)
            .Select(x => new { x.Id, x.ChaveOrigem }).ToDictionaryAsync(x => x.ChaveOrigem!, x => x.Id, ct);
        var itensSessao = sessao.Itens.ToDictionary(x => x.Id);
        var chavesCompletas = itens.Select(x => $"{cartaoId}|{x.Chave}").ToArray();
        var importadas = (await db.ContasPagar.AsNoTracking()
            .Where(x => x.CartaoId == cartaoId && x.ChaveSerieImportacaoCartao != null && chavesCompletas.Contains(x.ChaveSerieImportacaoCartao))
            .Select(x => x.ChaveSerieImportacaoCartao!).ToListAsync(ct)).ToHashSet();
        var faturaAberta = aberta.StatusFatura == StatusFaturaCartao.Aberta.ToString();
        var pagadorPadraoId = cartao.PagadorPadraoId ?? await PagadorUnicoAsync(ct);
        var membros = await PagadorSugeridoFatura.CarregarMembrosPadraoAsync(db,
            itensSessao.Values.SelectMany(x => PagadorSugeridoFatura.ContasDoItem(x.Preferencias, x.Sugestao))
                .Concat(itens.SelectMany(x => x.Opcoes?.Rateios?.Select(r => r.ContaGerencialId) ?? []))
                .Concat(contaGerencialPadraoId.HasValue ? [contaGerencialPadraoId.Value] : []), ct);

        int duplicadas = 0, possiveis = 0, fechada = 0;
        var erros = new List<string>();
        var criar = new List<ItemLoteFaturaRequest>();
        foreach (var item in itens)
        {
            if (!porChave.TryGetValue(item.Chave, out var itemId) || !itensSessao.TryGetValue(itemId, out var naSessao))
            {
                erros.Add($"\"{item.Item.Descricao}\": item não encontrado na revisão.");
                continue;
            }

            if (naSessao.Status != StatusItemConciliacao.Pendente.ToString() || importadas.Contains($"{cartaoId}|{item.Chave}"))
            {
                duplicadas++;
                continue;
            }

            if (!faturaAberta)
            {
                fechada++;
                continue;
            }

            if (!item.ImportarMesmoSeDuplicata && naSessao.Candidatos.Any(c => c.CorrespondenciaClara))
            {
                possiveis++;
                continue;
            }

            // Ordem de preenchimento, igual à tela: sugestão da IA configurada (que decidiu vendo a
            // memória no prompt, gravada na abertura da revisão), memória como reserva e, por
            // último, os padrões da conversa. Baixa confiança não decide vínculo.
            var preferencias = naSessao.Preferencias is { Origem: OrigemSugestaoFatura.Memoria } memorizadas ? memorizadas : null;
            var sugestaoBruta = naSessao.Sugestao;
            var sugestao = sugestaoBruta is { BaixaConfianca: true }
                ? sugestaoBruta with { RecebedorId = null, PagadorId = null, ContaGerencialId = null }
                : sugestaoBruta;
            var opcoes = item.Opcoes;
            var rateiosInformados = opcoes?.Rateios is { Count: > 0 } ? opcoes.Rateios : null;
            var contaPadrao = sugestao?.ContaGerencialId ?? contaGerencialPadraoId;
            // Rateio memorizado só vale se a IA não escolheu outra categoria única para o item.
            var rateiosMemoria = sugestao?.ContaGerencialId is { } categoriaIa
                && preferencias?.Rateios is { Count: > 0 } rateios
                && rateios.All(r => r.ContaGerencialId != categoriaIa)
                ? null : preferencias?.Rateios;
            // Pagador: o da conversa; senão a mesma ordem da tela (memória, membro padrão da conta
            // gerencial usada, sugestão, padrão do cartão ou único pagador).
            IReadOnlyCollection<Guid> contasDoItem = rateiosInformados is not null
                ? rateiosInformados.Select(x => x.ContaGerencialId).Distinct().ToArray()
                : rateiosMemoria is { Count: > 0 } rateiosUsados
                    ? rateiosUsados.Select(x => x.ContaGerencialId).Distinct().ToArray()
                    : contaPadrao.HasValue ? [contaPadrao.Value] : [];
            var pagador = opcoes?.PagadorId ?? pagadorId ?? PagadorSugeridoFatura.Resolver(preferencias?.PagadorId,
                PagadorSugeridoFatura.MembroComum(contasDoItem, membros), sugestao?.PagadorId, pagadorPadraoId).PagadorId;
            if (pagador is null)
            {
                erros.Add($"\"{item.Item.Descricao}\": informe o pagador (pagadorNome) ou defina o pagador padrão do cartão.");
                continue;
            }
            var recebedor = opcoes?.RecebedorId ?? sugestao?.RecebedorId ?? preferencias?.RecebedorId ?? recebedorPadraoId;
            if (recebedor is null)
            {
                erros.Add($"\"{item.Item.Descricao}\": a IA não identificou o recebedor; informe recebedorNome.");
                continue;
            }
            if (rateiosInformados is null && rateiosMemoria is not { Count: > 0 } && contaPadrao is null)
            {
                erros.Add($"\"{item.Item.Descricao}\": a IA não identificou a categoria; informe contaGerencialNome.");
                continue;
            }

            var descricao = opcoes?.Descricao ?? sugestao?.Descricao ?? preferencias?.Descricao ?? naSessao.DescricaoOriginal;
            criar.Add(new ItemLoteFaturaRequest(itemId, AcaoLoteFatura.Criar, Criar: new CriarItemFaturaRequest(
                descricao.Length > 200 ? descricao[..200] : descricao,
                recebedor.Value,
                pagador,
                formaPagamentoId,
                rateiosInformados ?? Ratear(rateiosMemoria, contaPadrao ?? rateiosMemoria![0].ContaGerencialId, naSessao.Valor),
                Recorrencia: opcoes?.Recorrencia,
                Reembolso: opcoes?.Reembolso,
                Observacao: opcoes?.Observacao ?? "Importação de fatura",
                // Sem pedido explícito, a importação pelo agente não aprende (a decisão foi da IA);
                // com aprender/campos informados, vale o mesmo aprendizado da tela.
                Aprender: opcoes?.Aprender ?? (opcoes?.CamposParaAprender is not null),
                CamposParaAprender: opcoes?.CamposParaAprender,
                PagadoresAdicionaisIds: opcoes?.PagadoresAdicionaisIds,
                ValoresPorPagador: opcoes?.ValoresPorPagador,
                ModoDivisao: opcoes?.ModoDivisao)));
        }

        var criadas = 0;
        foreach (var bloco in criar.Chunk(ConciliacaoFaturaLoteAppService.MaximoItens))
        {
            var resultado = await lote.ProcessarAsync(faturaId, sessaoId, new ProcessarLoteFaturaRequest(bloco), ct)
                ?? throw Erro("Revisão não encontrada.");
            criadas += resultado.Resultados.Count(x => x.Ok);
            erros.AddRange(resultado.Resultados.Where(x => !x.Ok)
                .Select(x => $"\"{itensSessao[x.ItemId].DescricaoOriginal}\": {x.Erro}"));
        }

        return new ConfirmacaoFaturaAgente(faturaId, sessaoId, criadas, duplicadas, possiveis, fechada, erros);
    }

    /// <summary>Abre a revisão a partir do arquivo anexado à conversa, com a mesma detecção de cartão e fatura do envio pela tela.</summary>
    public async Task<AberturaArquivoAgente> AbrirArquivoAsync(string caminho, string nomeArquivo, Guid? cartaoId, Guid? faturaId, CancellationToken ct)
    {
        var formato = ImportacaoFaturaAppService.IdentificarFormato(nomeArquivo) ?? throw Erro("Envie a fatura em PDF, CSV ou OFX.");
        DateOnly? vencimentoDaFatura = null;
        if (faturaId.HasValue)
        {
            vencimentoDaFatura = await db.FaturasCartao.AsNoTracking().Where(x => x.Id == faturaId.Value)
                .Select(x => (DateOnly?)x.DataVencimento).SingleOrDefaultAsync(ct) ?? throw Erro("Fatura não encontrada.");
        }

        await using var arquivo = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (arquivo.Length == 0) throw Erro("Arquivo vazio.");
        if (arquivo.Length > ImportacaoFaturaAppService.LimiteBytes(formato))
            throw Erro(formato == FormatoArquivo.Pdf ? PdfFaturaUpload.MensagemLimite : PdfFaturaUpload.MensagemLimiteTexto);
        if (formato == FormatoArquivo.Pdf && !await PdfFaturaUpload.TemAssinaturaPdfAsync(arquivo, ct)) throw Erro("O arquivo enviado não é um PDF.");
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(arquivo, ct));
        arquivo.Position = 0;

        var leitura = await importacao.LerArquivoAsync(arquivo, formato, vencimentoDaFatura, senha: null, ct);
        if (leitura.ProtegidoPorSenha) throw new PdfProtegidoPorSenhaException(false);

        var aberta = await abertura.AbrirAsync(new PedidoAberturaRevisao(nomeArquivo, hash, formato, leitura, cartaoId, faturaId), ct);
        var sessao = aberta.ConciliacaoId.HasValue ? await conciliacao.ObterAsync(aberta.FaturaId!.Value, aberta.ConciliacaoId.Value, ct) : null;
        return new AberturaArquivoAgente(aberta, sessao);
    }

    private async Task<Guid> InferirFormaPagamentoAsync(Guid cartaoId, CancellationToken ct)
    {
        var recente = await db.ContasPagar.AsNoTracking().Where(x => x.CartaoId == cartaoId)
            .OrderByDescending(x => x.DataEmissao).Select(x => (Guid?)x.FormaPagamentoId).FirstOrDefaultAsync(ct);
        return recente
            ?? await db.FormasPagamento.AsNoTracking().Where(x => x.EhCartao && x.Ativo).OrderBy(x => x.Nome)
                .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct)
            ?? throw Erro("Nenhuma forma de pagamento de cartão encontrada. Cadastre uma antes de importar a fatura.");
    }

    /// <summary>Só há um pagador ativo na família: não há o que perguntar.</summary>
    private async Task<Guid?> PagadorUnicoAsync(CancellationToken ct)
    {
        var pagadores = await db.Pessoas.AsNoTracking().Where(x => x.Ativo && x.EhPagador).Select(x => x.Id).Take(2).ToListAsync(ct);
        return pagadores.Count == 1 ? pagadores[0] : null;
    }

    private static IReadOnlyList<RateioRequest> Ratear(IReadOnlyList<RateioMemoriaResponse>? memorizados, Guid contaPadraoId, decimal valor)
    {
        if (memorizados is not { Count: > 0 }) return [new RateioRequest(contaPadraoId, valor)];

        var rateios = new List<RateioRequest>(memorizados.Count);
        var restante = valor;
        for (var i = 0; i < memorizados.Count; i++)
        {
            var parte = i == memorizados.Count - 1 ? restante : decimal.Round(valor * memorizados[i].Proporcao, 2, MidpointRounding.AwayFromZero);
            restante -= parte;
            rateios.Add(new RateioRequest(memorizados[i].ContaGerencialId, parte));
        }
        return rateios;
    }

    private static ApplicationValidationException Erro(string mensagem) => ValidationExceptionFactory.Create("Importacao", mensagem);
}
