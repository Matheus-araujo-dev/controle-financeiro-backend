using ControleFinanceiro.Application.FinanceAI;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Seguranca;

public sealed class AlertasEmailHtmlTests
{
    [Fact]
    public void HtmlDeVencimento_DeveCodificarDescricaoERecebedor()
    {
        var html = AlertasEmailPushService.ConstruirHtmlVencimento(
            [("<a href=\"https://x\">Pague aqui</a>", 10m, "<b>Loja</b>")], new DateOnly(2026, 12, 12), 1);

        html.Should().NotContain("<a href").And.NotContain("<b>Loja</b>");
        html.Should().Contain("&lt;a href=&quot;https://x&quot;&gt;").And.Contain("&lt;b&gt;Loja&lt;/b&gt;");
    }
}
