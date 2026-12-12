using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.FinanceAI.Agente;

public sealed class SelecaoFerramentasTests
{
    private static readonly IFinanceTool[] Todas =
    [
        new Ferramenta("criar_lancamento"), new Ferramenta("buscar_saldo_atual"), new Ferramenta("ferramenta_nova"),
        new Ferramenta("buscar_faturas_cartao"), new Ferramenta("gerar_excel"), new Ferramenta("buscar_investimentos"),
        new Ferramenta("iniciar_conciliacao_fatura"), new Ferramenta("comparar_meses")
    ];

    private static IEnumerable<string> Nomes(string mensagem, bool comAnexo = false, params string[] usadas) =>
        SelecaoFerramentas.Selecionar(Todas, mensagem, usadas, comAnexo).Select(t => t.Name);

    [Fact]
    public void MensagemSimples_EnviaSoONucleoEFerramentasForaDosGrupos()
    {
        Nomes("gastei 50 no mercado hoje").Should().BeEquivalentTo("criar_lancamento", "buscar_saldo_atual", "ferramenta_nova");
    }

    [Fact]
    public void AssuntoDaMensagem_IncluiOGrupoIgnorandoAcentosECaixa()
    {
        Nomes("Quanto está a FATURA do cartão?").Should().Contain("buscar_faturas_cartao").And.NotContain("gerar_excel");
        Nomes("me manda uma planilha e compare com o mês passado").Should().Contain(["gerar_excel", "comparar_meses"]);
        Nomes("como estão meus investimentos").Should().Contain("buscar_investimentos");
    }

    [Fact]
    public void ComAnexo_IncluiFaturaEConciliacao()
    {
        Nomes("segue", comAnexo: true).Should().Contain(["iniciar_conciliacao_fatura", "buscar_faturas_cartao"]);
    }

    [Fact]
    public void FerramentaUsadaNaConversa_ContinuaDisponivelNaConfirmacao()
    {
        Nomes("sim", false, "gerar_excel").Should().Contain("gerar_excel");
    }

    private sealed class Ferramenta(string nome) : IFinanceTool
    {
        public string Name => nome;
        public string Description => nome;
        public string InputSchema => "{}";
        public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken) => Task.FromResult("{}");
    }
}
