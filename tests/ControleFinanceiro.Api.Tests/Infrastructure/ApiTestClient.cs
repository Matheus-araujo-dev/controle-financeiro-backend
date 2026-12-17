using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ControleFinanceiro.Api.Tests.Financeiro;
using ControleFinanceiro.Contracts.Cadastros.ContasBancarias;
using ControleFinanceiro.Contracts.Cadastros.ContasGerenciais;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.Common;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// TST-08: chamadas da API tipadas pelos DTOs de <c>ControleFinanceiro.Contracts</c>, com as mesmas opções de
/// JSON da API (enums como texto). Renomear ou acrescentar um campo obrigatório no contrato quebra a
/// compilação dos testes em vez de só o runtime. Prefira estas extensões a objetos anônimos e records locais.
/// </summary>
internal static class ApiTestClient
{
    public static readonly JsonSerializerOptions Json = CriarOpcoes();

    private static JsonSerializerOptions CriarOpcoes()
    {
        var opcoes = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        opcoes.Converters.Add(new JsonStringEnumConverter());
        return opcoes;
    }

    public static async Task<T> LerAsync<T>(this HttpResponseMessage resposta)
    {
        var corpo = await resposta.Content.ReadAsStringAsync();
        if (!resposta.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{(int)resposta.StatusCode} {resposta.StatusCode}: {corpo}");
        }

        return JsonSerializer.Deserialize<T>(corpo, Json)
            ?? throw new InvalidOperationException($"Resposta vazia ao ler {typeof(T).Name}.");
    }

    public static async Task<T> ObterAsync<T>(this HttpClient client, string url) =>
        await (await client.GetAsync(url)).LerAsync<T>();

    public static Task<HttpResponseMessage> EnviarAsync<TCorpo>(this HttpClient client, string url, TCorpo corpo) =>
        client.PostAsJsonAsync(url, corpo, Json);

    /// <summary>
    /// Requisição de conta a pagar com os defaults usados nos testes: conta manual de parcela única, rateada
    /// inteira na conta gerencial de despesa da fixture.
    /// </summary>
    public static CriarContaPagarRequest NovaContaPagar(
        FinancialFixtureSeed.FixtureIds fixture,
        decimal valor,
        DateOnly dataEmissao,
        DateOnly dataVencimento,
        string descricao,
        Guid? formaPagamentoId = null,
        Guid? cartaoId = null,
        Guid? pagadorId = null,
        int quantidadeParcelas = 1,
        RecorrenciaConfigRequest? recorrencia = null,
        Guid? contaGerencialId = null,
        string? numeroDocumento = null,
        string? observacao = null) =>
        new(
            OrigemCompraPlanejadaId: null,
            NumeroDocumento: numeroDocumento,
            DataEmissao: dataEmissao,
            // Recorrência exige membro responsável: sem pagador explícito, usa o membro da família.
            PagadorId: pagadorId ?? (recorrencia is null ? null : fixture.MembroId),
            RecebedorId: fixture.RecebedorId,
            DataVencimento: dataVencimento,
            FormaPagamentoId: formaPagamentoId ?? fixture.FormaPagamentoManualId,
            CartaoId: cartaoId,
            ContaBancariaId: null,
            DataLiquidacao: null,
            ValorOriginal: valor,
            ValorDesconto: 0m,
            ValorJuros: 0m,
            ValorMulta: 0m,
            QuantidadeParcelas: quantidadeParcelas,
            Descricao: descricao,
            Observacao: observacao,
            Rateios: [new RateioRequest(contaGerencialId ?? fixture.ContaGerencialDespesaId, valor)],
            Recorrencia: recorrencia);

    public static async Task<ContaPagarDetalheResponse> CriarContaPagarAsync(this HttpClient client, CriarContaPagarRequest request) =>
        await (await client.EnviarAsync("/api/v1/contas-pagar", request)).LerAsync<ContaPagarDetalheResponse>();

    /// <summary>Compra no cartão da fixture, à vista, com o pagador da fixture.</summary>
    public static Task<ContaPagarDetalheResponse> CriarCompraCartaoAsync(
        this HttpClient client,
        FinancialFixtureSeed.FixtureIds fixture,
        DateOnly dataCompra,
        decimal valor,
        string descricao,
        int quantidadeParcelas = 1) =>
        client.CriarContaPagarAsync(NovaContaPagar(
            fixture, valor, dataCompra, dataCompra.AddDays(30), descricao,
            formaPagamentoId: fixture.FormaPagamentoCartaoId,
            cartaoId: fixture.CartaoId,
            pagadorId: fixture.PagadorId,
            quantidadeParcelas: quantidadeParcelas));

    /// <summary>
    /// Compra no cartão com tudo explícito. <paramref name="pagadorId"/> nulo significa compra sem pagador
    /// (não é trocado pelo pagador da fixture).
    /// </summary>
    public static async Task<Guid> CriarCompraCartaoAsync(
        this HttpClient client,
        FinancialFixtureSeed.FixtureIds fixture,
        DateOnly dataCompra,
        DateOnly dataVencimento,
        decimal valor,
        string descricao,
        Guid? pagadorId,
        Guid? cartaoId = null,
        Guid? contaGerencialId = null,
        string? numeroDocumento = null,
        string? observacao = null)
    {
        var request = NovaContaPagar(
            fixture, valor, dataCompra, dataVencimento, descricao,
            formaPagamentoId: fixture.FormaPagamentoCartaoId,
            cartaoId: cartaoId ?? fixture.CartaoId,
            pagadorId: pagadorId,
            contaGerencialId: contaGerencialId,
            numeroDocumento: numeroDocumento,
            observacao: observacao);
        return (await client.CriarContaPagarAsync(request)).Id;
    }

    /// <summary>Conta bancária ativa.</summary>
    public static async Task<Guid> CriarContaBancariaAsync(
        this HttpClient client,
        string nome,
        string banco = "Banco Teste",
        decimal saldoInicial = 0m,
        DateOnly? dataSaldoInicial = null,
        string? agencia = null,
        string? numeroConta = null,
        string? tipoConta = null)
    {
        var request = new CriarContaBancariaRequest(
            nome, banco, agencia, numeroConta, tipoConta, saldoInicial,
            dataSaldoInicial ?? new DateOnly(2026, 1, 1), LimiteCartoesCompartilhado: null, Ativo: true);
        return (await (await client.EnviarAsync("/api/v1/contas-bancarias", request)).LerAsync<IdResposta>()).Id;
    }

    /// <summary>Conta gerencial ativa que aceita o tipo informado.</summary>
    public static async Task<Guid> CriarContaGerencialAsync(
        this HttpClient client,
        string codigo,
        string descricao,
        ContaGerencialTipo tipo,
        Guid? contaPaiId = null)
    {
        var request = new CriarContaGerencialRequest(
            codigo, descricao, tipo, contaPaiId, MembroPadraoId: null, Ativo: true, EhPadraoRecebimentoFaturaCartao: false);
        return (await (await client.EnviarAsync("/api/v1/contas-gerenciais", request)).LerAsync<IdResposta>()).Id;
    }

    private sealed record IdResposta(Guid Id);
}
