using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Cadastros.FormasPagamento;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.Auditoria;

/// <summary>Como um campo gravado na trilha é exibido.</summary>
public enum TipoCampoAuditoria
{
    Texto,
    Moeda,
    Data,
    SimNao,
    Numero,
    Percentual,
    /// <summary>Id de outro cadastro: exibido pelo nome (pessoa, categoria, conta…).</summary>
    Referencia,
    /// <summary>Enum gravado como número: exibido pelo nome.</summary>
    Enumeracao,
    /// <summary>JSON aninhado (modelo da recorrência): cada chave vira um campo.</summary>
    Modelo,
    /// <summary>Códigos de pagamento por competência ({"2026-03": "código"}).</summary>
    CodigosPorCompetencia,
    /// <summary>Lista de rateios ({ContaGerencialId, Valor}) exibida como "Categoria: valor".</summary>
    Rateios
}

/// <summary>Cadastro referenciado por um campo de id.</summary>
public enum TipoReferenciaAuditoria
{
    Pessoa,
    ContaGerencial,
    Cartao,
    ContaBancaria,
    FormaPagamento,
    StatusConta,
    RegraRecorrencia,
    FaturaCartao,
    Plano
}

public sealed record CampoAuditoria(
    string Rotulo,
    TipoCampoAuditoria Tipo,
    TipoReferenciaAuditoria? Referencia = null,
    Type? Enumeracao = null);

/// <summary>Entidade com histórico: slug da rota, nome gravado na trilha, rótulo e campos exibidos.</summary>
public sealed record TipoEntidadeAuditoria(
    string Slug,
    string EntityName,
    string Rotulo,
    IReadOnlyDictionary<string, CampoAuditoria> Campos);

/// <summary>
/// Entidades com tela e MCP cujo histórico é exibido, e o rótulo amigável de cada campo. Campo fora
/// do catálogo (ids técnicos, carimbos de data) não aparece no histórico.
/// </summary>
public static class CatalogoAuditoria
{
    private static CampoAuditoria T(string rotulo) => new(rotulo, TipoCampoAuditoria.Texto);
    private static CampoAuditoria M(string rotulo) => new(rotulo, TipoCampoAuditoria.Moeda);
    private static CampoAuditoria D(string rotulo) => new(rotulo, TipoCampoAuditoria.Data);
    private static CampoAuditoria B(string rotulo) => new(rotulo, TipoCampoAuditoria.SimNao);
    private static CampoAuditoria N(string rotulo) => new(rotulo, TipoCampoAuditoria.Numero);
    private static CampoAuditoria P(string rotulo) => new(rotulo, TipoCampoAuditoria.Percentual);
    private static CampoAuditoria R(string rotulo, TipoReferenciaAuditoria referencia) => new(rotulo, TipoCampoAuditoria.Referencia, referencia);
    private static CampoAuditoria E<TEnum>(string rotulo) where TEnum : struct, Enum => new(rotulo, TipoCampoAuditoria.Enumeracao, Enumeracao: typeof(TEnum));

    private static Dictionary<string, CampoAuditoria> Campos(params (string Nome, CampoAuditoria Campo)[] campos) =>
        campos.ToDictionary(c => c.Nome, c => c.Campo, StringComparer.OrdinalIgnoreCase);

    private static (string, CampoAuditoria)[] CamposLancamento(string contraparte, string contraparteId, string titular, string titularId) =>
    [
        ("Descricao", T("Descrição")),
        ("NumeroDocumento", T("Nº documento")),
        ("DataEmissao", D("Data de emissão")),
        ("DataVencimento", D("Vencimento")),
        ("DataLiquidacao", D("Data de liquidação")),
        ("DataCompra", D("Data da compra")),
        (contraparteId, R(contraparte, TipoReferenciaAuditoria.Pessoa)),
        (titularId, R(titular, TipoReferenciaAuditoria.Pessoa)),
        ("FormaPagamentoId", R("Forma de pagamento", TipoReferenciaAuditoria.FormaPagamento)),
        ("CartaoId", R("Cartão", TipoReferenciaAuditoria.Cartao)),
        ("ContaBancariaId", R("Conta bancária", TipoReferenciaAuditoria.ContaBancaria)),
        ("FaturaCartaoId", R("Fatura", TipoReferenciaAuditoria.FaturaCartao)),
        ("StatusContaId", R("Status", TipoReferenciaAuditoria.StatusConta)),
        ("RegraRecorrenciaId", R("Recorrência", TipoReferenciaAuditoria.RegraRecorrencia)),
        ("PlanoId", R("Plano", TipoReferenciaAuditoria.Plano)),
        ("ValorOriginal", M("Valor original")),
        ("ValorDesconto", M("Desconto")),
        ("ValorJuros", M("Juros")),
        ("ValorMulta", M("Multa")),
        ("ValorLiquido", M("Valor líquido")),
        ("QuantidadeParcelas", N("Parcelas")),
        ("NumeroParcela", N("Nº parcela")),
        ("Observacao", T("Observações")),
        ("EhRecorrente", B("Recorrente")),
        ("Origem", E<OrigemLancamento>("Origem do lançamento")),
        ("CompetenciaRecorrencia", D("Competência da recorrência")),
        ("RemovidaDaFatura", B("Removida da fatura")),
        ("CodigoPagamento", T("Código de pagamento")),
        ("TipoCodigoPagamento", E<TipoCodigoPagamento>("Tipo do código de pagamento")),
        ("CanceladaPorPausaRecorrencia", B("Cancelada pela pausa da recorrência")),
    ];

    public static IReadOnlyList<TipoEntidadeAuditoria> Tipos { get; } =
    [
        new("contas-pagar", "ContaPagar", "Conta a pagar",
            Campos(CamposLancamento("Recebedor", "RecebedorId", "Pagador", "PagadorId"))),
        new("contas-receber", "ContaReceber", "Conta a receber",
            Campos(CamposLancamento("Pagador", "PagadorId", "Recebedor", "RecebedorId"))),
        new("transferencias", "Transferencia", "Transferência", Campos(
            ("ContaBancariaOrigemId", R("Conta de origem", TipoReferenciaAuditoria.ContaBancaria)),
            ("ContaBancariaDestinoId", R("Conta de destino", TipoReferenciaAuditoria.ContaBancaria)),
            ("Valor", M("Valor")),
            ("DataTransferencia", D("Data")),
            ("Descricao", T("Descrição")),
            ("Cancelada", B("Cancelada")))),
        new("pessoas", "Pessoa", "Pessoa", Campos(
            ("Nome", T("Nome")),
            ("TipoPessoa", E<TipoPessoa>("Tipo de pessoa")),
            ("CpfCnpj", T("CPF/CNPJ")),
            ("Email", T("E-mail")),
            ("Telefone", T("Telefone")),
            ("Observacao", T("Observações")),
            ("Ativo", B("Ativo")),
            ("Status", E<StatusPessoa>("Situação do cadastro")),
            ("SugestaoPromocaoDispensadaEmUtc", D("Sugestão de promover dispensada em")),
            ("ContasNaDispensaSugestao", N("Contas na dispensa da sugestão")),
            ("EhPagador", B("Pagador")),
            ("EhRecebedor", B("Recebedor")),
            ("ContaGerencialDespesaId", R("Categoria de despesa padrão", TipoReferenciaAuditoria.ContaGerencial)),
            ("ContaGerencialReceitaId", R("Categoria de receita padrão", TipoReferenciaAuditoria.ContaGerencial)))),
        new("contas-gerenciais", "ContaGerencial", "Categoria", Campos(
            ("Codigo", T("Código")),
            ("Descricao", T("Descrição")),
            ("Tipo", E<TipoContaGerencial>("Tipo")),
            ("ContaPaiId", R("Categoria pai", TipoReferenciaAuditoria.ContaGerencial)),
            ("MembroPadraoId", R("Membro padrão", TipoReferenciaAuditoria.Pessoa)),
            ("Ativo", B("Ativa")),
            ("EhPadraoRecebimentoFaturaCartao", B("Padrão para fatura de cartão")),
            ("ContaGerencialContrariaId", R("Categoria contrária", TipoReferenciaAuditoria.ContaGerencial)))),
        new("recorrencias", "RegraRecorrencia", "Recorrência", Campos(
            ("TipoLancamento", E<TipoLancamentoRecorrencia>("Tipo de lançamento")),
            ("TipoPeriodicidade", E<TipoPeriodicidadeRecorrencia>("Periodicidade")),
            ("TipoDia", E<TipoDiaRecorrencia>("Tipo de dia")),
            ("DiaOrdemMensal", N("Dia do mês")),
            ("DataInicio", D("Início")),
            ("DataFim", D("Fim")),
            ("Ativa", B("Ativa")),
            ("Encerrada", B("Encerrada")),
            ("GerarAPartirDe", D("Gerar a partir de")),
            ("PermiteEdicaoOcorrenciaIndividual", B("Permite editar ocorrência")),
            ("Observacao", T("Observações")),
            ("TemplateJson", new CampoAuditoria("Modelo", TipoCampoAuditoria.Modelo)),
            ("CodigosPagamentoJson", new CampoAuditoria("Código de pagamento", TipoCampoAuditoria.CodigosPorCompetencia)))),
        new("faturas", "FaturaCartao", "Fatura de cartão", Campos(
            ("CartaoId", R("Cartão", TipoReferenciaAuditoria.Cartao)),
            ("Competencia", T("Competência")),
            ("DataFechamento", D("Fechamento")),
            ("DataVencimento", D("Vencimento")),
            ("ValorTotal", M("Valor total")),
            ("ValorConferido", M("Valor conferido")),
            ("ValorDocumento", M("Valor do documento")),
            ("DataPagamento", D("Data de pagamento")),
            ("ContaBancariaPagamentoId", R("Conta de pagamento", TipoReferenciaAuditoria.ContaBancaria)),
            ("Status", E<StatusFaturaCartao>("Status")),
            ("Observacao", T("Observações")),
            ("CodigoPagamento", T("Código de pagamento")),
            ("TipoCodigoPagamento", E<TipoCodigoPagamento>("Tipo do código de pagamento")))),
        new("cartoes", "Cartao", "Cartão", Campos(
            ("Nome", T("Nome")),
            ("Bandeira", T("Bandeira")),
            ("NumeroFinal", T("Final")),
            ("DiaFechamentoFatura", N("Dia de fechamento")),
            ("DiaVencimentoFatura", N("Dia de vencimento")),
            ("ContaBancariaPagamentoPadraoId", R("Conta de pagamento padrão", TipoReferenciaAuditoria.ContaBancaria)),
            ("LimiteCredito", M("Limite")),
            ("Ativo", B("Ativo")),
            ("Icone", T("Ícone")),
            ("Cor", T("Cor")),
            ("RecebedorPadraoFaturaId", R("Recebedor padrão da fatura", TipoReferenciaAuditoria.Pessoa)),
            ("FormaPagamentoPadraoFaturaId", R("Forma de pagamento padrão da fatura", TipoReferenciaAuditoria.FormaPagamento)),
            ("PagadorPadraoId", R("Pagador padrão", TipoReferenciaAuditoria.Pessoa)))),
        new("contas-bancarias", "ContaBancaria", "Conta bancária", Campos(
            ("Nome", T("Nome")),
            ("Banco", T("Banco")),
            ("Agencia", T("Agência")),
            ("NumeroConta", T("Número da conta")),
            ("TipoConta", T("Tipo de conta")),
            ("SaldoInicial", M("Saldo inicial")),
            ("DataSaldoInicial", D("Data do saldo inicial")),
            ("LimiteCartoesCompartilhado", M("Limite compartilhado dos cartões")),
            ("Ativo", B("Ativa")),
            ("Icone", T("Ícone")),
            ("Cor", T("Cor")))),
        new("formas-pagamento", "FormaPagamento", "Forma de pagamento", Campos(
            ("Nome", T("Nome")),
            ("Tipo", E<TipoFormaPagamento>("Tipo")),
            ("EhCartao", B("É cartão")),
            ("BaixarAutomaticamente", B("Baixar automaticamente")),
            ("Ativo", B("Ativa")))),
    ];

    /// <summary>Campos do modelo (TemplateJson) de uma recorrência, exibidos como "Modelo · campo".</summary>
    public static IReadOnlyDictionary<string, CampoAuditoria> CamposModelo { get; } =
        Campos([.. CamposLancamento("Recebedor", "RecebedorId", "Pagador", "PagadorId"),
            ("Rateios", new CampoAuditoria("Categorias", TipoCampoAuditoria.Rateios))]);

    private static readonly Dictionary<string, TipoEntidadeAuditoria> PorSlug =
        Tipos.ToDictionary(t => t.Slug, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, TipoEntidadeAuditoria> PorEntidade =
        Tipos.ToDictionary(t => t.EntityName, StringComparer.Ordinal);

    public static TipoEntidadeAuditoria? ObterPorSlug(string? slug) =>
        slug is not null && PorSlug.TryGetValue(slug, out var tipo) ? tipo : null;

    public static TipoEntidadeAuditoria? ObterPorEntidade(string entityName) =>
        PorEntidade.TryGetValue(entityName, out var tipo) ? tipo : null;
}
