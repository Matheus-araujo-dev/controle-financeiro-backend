using System.Text.Json;
using ControleFinanceiro.Contracts.Financeiro.Common;

namespace ControleFinanceiro.Contracts.Conciliacao;

public sealed record VincularItemFaturaRequest(Guid ContaPagarId, decimal ValorEsperadoSistema, bool UsarValorFatura, bool Aprender = true, IReadOnlyList<string>? CamposParaAprender = null, ReembolsoFaturaConfig? Reembolso = null,
    // A conta tem parcela diferente da do item (ex.: lançada 1/1 e parcelada pelo banco): o vínculo só
    // é aceito com esta confirmação explícita. A parcela da conta não é alterada.
    bool AceitarParcelaDivergente = false);
public sealed record RateioConciliacaoResponse(Guid ContaGerencialId, decimal Valor);
public sealed record ContaConciliacaoResponse(Guid Id, DateOnly DataCompra, string Descricao, decimal Valor,
    int NumeroParcela, int QuantidadeParcelas, Guid? PagadorId, Guid RecebedorId,
    Guid FormaPagamentoId, Guid? RegraRecorrenciaId, Guid? GrupoReembolsoId,
    IReadOnlyList<RateioConciliacaoResponse> Rateios);
public sealed record CandidatoConciliacaoResponse(Guid ContaId, decimal Diferenca, int Pontos, string Motivo, bool CorrespondenciaClara,
    // Candidato "a conferir": nunca vem pré-selecionado e exige AceitarParcelaDivergente no vínculo.
    bool ParcelamentoDivergente = false);
public sealed record ItemFaturaConciliacaoResponse(Guid Id, DateOnly Data, string DescricaoOriginal, decimal Valor,
    int NumeroParcela, int QuantidadeParcelas, string Status, Guid? ContaPagarVinculadaId,
    decimal? ValorAnteriorSistema, IReadOnlyList<CandidatoConciliacaoResponse> Candidatos, PreferenciasFaturaResponse? Preferencias = null, JsonElement? Rascunho = null, DateTime AtualizadoEmUtc = default,
    // Sugestão automática gravada no envio do arquivo para itens sem memória nem histórico (R2-IMP-01).
    SugestaoItemConciliacaoResponse? Sugestao = null,
    // Pagador já resolvido para o item pendente e de onde veio: "memoria", "contaGerencial" (membro
    // padrão da conta gerencial), "sugestao" (histórico ou IA) ou "padrao" (cartão ou único pagador).
    Guid? PagadorSugeridoId = null, string? OrigemPagador = null);
public sealed record ConciliacaoFaturaResponse(Guid Id, Guid FaturaId, string NomeArquivo, string Status,
    IReadOnlyList<ItemFaturaConciliacaoResponse> Itens, IReadOnlyList<ContaConciliacaoResponse> ContasSistema, string? AvisoLeitura = null, decimal? TotalDocumento = null,
    Guid? CartaoId = null, Guid? PagadorPadraoId = null,
    // Leitura parcial (R2-IMP-16): a soma dos itens não fecha com o total do documento. Nada é
    // confirmado antes do aceite (AceitarLeituraParcial no lote ou POST .../aceitar-leitura-parcial).
    bool LeituraParcial = false, decimal? DiferencaLeitura = null, bool LeituraParcialAceita = false);

public sealed record ReembolsoFaturaConfig(bool ParcelarIgual, decimal ValorTotal, IReadOnlyList<Guid> PagadoresIds,
    Guid FormaPagamentoId, DateOnly DataVencimento, string Descricao, string? Observacao, IReadOnlyList<RateioRequest> Rateios);
public sealed record CriarItemFaturaRequest(string Descricao, Guid RecebedorId, Guid? PagadorId,
    Guid FormaPagamentoId, IReadOnlyList<RateioRequest> Rateios, RecorrenciaConfigRequest? Recorrencia,
    ReembolsoFaturaConfig? Reembolso, string? Observacao, bool Aprender = true, IReadOnlyList<string>? CamposParaAprender = null,
    IReadOnlyList<Guid>? PagadoresAdicionaisIds = null, IReadOnlyList<decimal>? ValoresPorPagador = null,
    // Com 2+ pagadores: uma conta por pagador (padrão) ou uma conta única com as cotas.
    ModoDivisaoConta? ModoDivisao = null);

public sealed record RateioMemoriaResponse(Guid ContaGerencialId, decimal Proporcao);
public sealed record PreferenciasFaturaResponse(string? Descricao, Guid? PagadorId, Guid? RecebedorId,
    IReadOnlyList<RateioMemoriaResponse>? Rateios, bool? EhRecorrente, bool? GerarReembolso, IReadOnlyList<Guid>? ReembolsoPagadoresIds,
    IReadOnlyList<Guid>? PagadoresAdicionaisIds = null,
    Guid? ReembolsoFormaPagamentoId = null, IReadOnlyList<RateioMemoriaResponse>? ReembolsoRateios = null,
    // De onde veio o preenchimento: "memoria" (confirmação anterior do estabelecimento) ou
    // "historico" (contas a pagar anteriores do mesmo estabelecimento). Confiança de 0 a 1.
    string? Origem = null, double? Confianca = null);

public sealed record RascunhoFaturaRequest(JsonElement Dados, DateTime AtualizadoEmUtc);
public sealed record RascunhoFaturaResponse(DateTime AtualizadoEmUtc);
// TotalItens e ItensConciliados: quantos itens o arquivo trouxe e quantos já foram vinculados, criados ou ignorados.
public sealed record RevisaoFaturaResumoResponse(Guid Id, string NomeArquivo, string Status, DateTime CriadoEmUtc, int TotalItens = 0, int ItensConciliados = 0);

public sealed record PreviaReembolsoFaturaRequest(Guid? ContaPagarId, bool ParcelarIgual, decimal ValorTotal,
    IReadOnlyList<Guid> PagadoresIds, DateOnly DataVencimento);
public sealed record PreviaReembolsoFaturaResponse(Guid PagadorId, string PagadorNome, int NumeroParcela,
    int QuantidadeParcelas, decimal Valor, DateOnly DataVencimento);

public sealed record SugestaoItemConciliacaoResponse(Guid ItemId, string? Descricao, Guid? RecebedorId, Guid? PagadorId, Guid? ContaGerencialId, double Confianca,
    // "ia" (modelo de linguagem) ou "cadastro" (nome do estabelecimento casado com um recebedor cadastrado).
    string Origem = OrigemSugestaoFatura.Ia,
    // A IA não tem base para categorizar (nome cortado/genérico): a revisão destaca o item em vez
    // de fingir certeza, e a confirmação automática não usa os IDs sugeridos.
    bool BaixaConfianca = false,
    string? MotivoBaixaConfianca = null,
    // Nenhum cadastro adequado foi encontrado: nome sugerido para CRIAR categoria/recebedor.
    // É só sugestão para o usuário ver e aprovar na revisão; nada é criado silenciosamente.
    string? CategoriaSugeridaNova = null,
    string? RecebedorSugeridoNovo = null);
public sealed record SugestoesConciliacaoResponse(IReadOnlyList<SugestaoItemConciliacaoResponse> Sugestoes);

public static class OrigemSugestaoFatura
{
    public const string Memoria = "memoria";
    public const string Historico = "historico";
    public const string Ia = "ia";
    public const string Cadastro = "cadastro";
}

// ── Lote (R2-IMP-06) ─────────────────────────────────────────────────────────

public static class AcaoLoteFatura
{
    public const string Vincular = "vincular";
    public const string Criar = "criar";
    public const string Ignorar = "ignorar";
}

public sealed record ItemLoteFaturaRequest(Guid ItemId, string Acao, VincularItemFaturaRequest? Vincular = null, CriarItemFaturaRequest? Criar = null);
public sealed record ProcessarLoteFaturaRequest(IReadOnlyList<ItemLoteFaturaRequest> Itens,
    // Aceite explícito da leitura parcial (soma dos itens diferente do total do documento). Fica gravado na sessão.
    bool AceitarLeituraParcial = false);
public sealed record ResultadoItemLoteFaturaResponse(Guid ItemId, bool Ok, string? Erro = null);
public sealed record ProcessarLoteFaturaResponse(IReadOnlyList<ResultadoItemLoteFaturaResponse> Resultados, ConciliacaoFaturaResponse Sessao);

public sealed record RascunhoLoteItemRequest(Guid ItemId, JsonElement Dados, DateTime AtualizadoEmUtc);
public sealed record SalvarRascunhosFaturaRequest(IReadOnlyList<RascunhoLoteItemRequest> Itens);
public sealed record ResultadoRascunhoLoteResponse(Guid ItemId, bool Ok, DateTime? AtualizadoEmUtc = null, string? Erro = null, bool Conflito = false);
public sealed record SalvarRascunhosFaturaResponse(IReadOnlyList<ResultadoRascunhoLoteResponse> Resultados);

// ── Entrada única de importação (R2-IMP-04/05/14) ────────────────────────────

public sealed record CartaoImportacaoResponse(Guid Id, string Nome, string Bandeira, string NumeroFinal, Guid? PagadorPadraoId = null);

public static class CriterioDeteccaoCartao
{
    public const string Informado = "informado";
    public const string FinalDoCartao = "finalDoCartao";
    public const string UnicoCartaoAtivo = "unicoCartaoAtivo";
}

public static class MotivoAmbiguidadeImportacao
{
    public const string CartaoNaoIdentificado = "cartaoNaoIdentificado";
    public const string VariosCartoesCorrespondem = "variosCartoesCorrespondem";
}

public static class StatusImportacaoFaturaApi
{
    public const string Processando = "processando";
    public const string Concluida = "concluida";
    public const string AguardandoCartao = "aguardandoCartao";
    public const string AguardandoSenha = "aguardandoSenha";
    public const string Falhou = "falhou";
}

public static class CodigoErroImportacaoFatura
{
    public const string SenhaObrigatoria = "PDF_SENHA_OBRIGATORIA";
    public const string SenhaInvalida = "PDF_SENHA_INVALIDA";
    public const string ArquivoInvalido = "ARQUIVO_INVALIDO";
    public const string RegraDeNegocio = "BUSINESS_RULE";
    public const string ErroInterno = "ERRO_INTERNO";
    public const string Expirada = "IMPORTACAO_EXPIRADA";
    public const string Cancelada = "IMPORTACAO_CANCELADA";
}

public sealed record AmbiguidadeImportacaoResponse(string Motivo, string Mensagem, IReadOnlyList<string> FinaisNoArquivo,
    IReadOnlyList<CartaoImportacaoResponse> Cartoes);

public sealed record ErroImportacaoFaturaResponse(string Codigo, string Mensagem);

/// <summary>
/// Estado de um envio de fatura. O envio responde 202 com <c>status = "processando"</c>; a tela
/// consulta <c>GET /api/v1/faturas/importacoes/{id}</c> até o status sair de "processando".
/// </summary>
public sealed record ImportacaoFaturaResponse(
    Guid Id,
    // "processando", "concluida", "aguardandoCartao", "aguardandoSenha" ou "falhou".
    string Status,
    // "fila", "leitura", "deteccao", "sugestoes" ou "concluida".
    string Etapa,
    string NomeArquivo,
    Guid? FaturaId,
    Guid? ConciliacaoId,
    CartaoImportacaoResponse? CartaoDetectado,
    // Como o cartão foi escolhido: "informado", "finalDoCartao" ou "unicoCartaoAtivo".
    string? CriterioCartao,
    DateOnly? VencimentoDetectado,
    // O arquivo não traz vencimento (CSV, OFX, PDF genérico): foi calculado pelos dias do cartão.
    bool VencimentoInferido,
    bool FaturaCriada,
    bool SessaoReutilizada,
    string? StatusFatura,
    int TotalItens,
    // Os itens lidos não fecham com o total impresso; confirmar exige aceite explícito.
    bool LeituraParcial,
    decimal? DiferencaLeitura,
    AmbiguidadeImportacaoResponse? Ambiguidade,
    ErroImportacaoFaturaResponse? Erro,
    IReadOnlyList<string> Avisos,
    DateTime CriadoEmUtc,
    DateTime AtualizadoEmUtc);

public sealed record RetomarImportacaoFaturaRequest(Guid? CartaoId = null, string? Senha = null);

/// <summary>
/// Confirmação da revisão de fatura numa operação só (tela, API e MCP): o servidor divide os itens
/// em blocos, aplica o aceite da leitura parcial e exige esse aceite antes de gravar qualquer item.
/// </summary>
public sealed record ProcessarRevisaoFaturaRequest(IReadOnlyList<ItemLoteFaturaRequest> Itens,
    bool AceitarLeituraParcial = false);
public sealed record ProcessarRevisaoFaturaResponse(int Total, int Concluidos, int Falhas,
    bool RevisaoConcluida, IReadOnlyList<ResultadoItemLoteFaturaResponse> Resultados, ConciliacaoFaturaResponse Sessao);
