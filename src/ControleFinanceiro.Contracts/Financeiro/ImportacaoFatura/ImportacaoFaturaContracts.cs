namespace ControleFinanceiro.Contracts.Financeiro.ImportacaoFatura;

public sealed record ImportacaoFaturaItemPreview(
    DateOnly DataTransacao,
    string Descricao,
    decimal Valor,
    bool JaImportado,
    string ChaveImportacao,
    DateOnly? DataVencimentoFatura = null,
    int NumeroParcela = 1,
    int QuantidadeParcelas = 1,
    // Casa com conta ja lancada no cartao (mesmo valor e data da compra +-1 dia) sem a mesma chave de importacao.
    bool PossivelDuplicata = false,
    // A competencia do item ja esta com a fatura fechada ou paga: nao sera importado.
    bool FaturaFechada = false);

public sealed record ImportacaoFaturaPreviewResponse(
    IReadOnlyCollection<ImportacaoFaturaItemPreview> Itens,
    decimal ValorTotal,
    int TotalItens,
    string? AvisoFormato);

public sealed record ImportacaoFaturaItemConfirmar(
    DateOnly DataTransacao,
    string Descricao,
    decimal Valor,
    string ChaveImportacao,
    Guid? ContaGerencialId = null,
    DateOnly? DataVencimentoFatura = null,
    int NumeroParcela = 1,
    int QuantidadeParcelas = 1,
    // Importa mesmo quando o item casa com conta ja lancada no cartao (possivel duplicata).
    bool ImportarMesmoSeDuplicata = false);  // ContaGerencialId sobrescreve ContaGerencialPadraoId quando informado

public sealed record ConfirmarImportacaoFaturaRequest(
    Guid CartaoId,
    Guid RecebedorPadraoId,
    IReadOnlyCollection<ImportacaoFaturaItemConfirmar> Itens,
    Guid? FormaPagamentoId = null,
    Guid? ContaGerencialPadraoId = null);

public sealed record ConfirmarImportacaoFaturaResponse(
    int ContasCriadas,
    int ContasDuplicadas,
    int ContasPossivelmenteDuplicadas = 0,
    int ItensEmFaturaFechada = 0);
