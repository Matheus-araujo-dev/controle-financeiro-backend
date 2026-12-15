using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.Notificacoes;
using ControleFinanceiro.Domain.FinanceAI;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Seguranca;

public sealed class AlertasEmailHtmlTests
{
    [Fact]
    public void HtmlDoAlerta_DeveCodificarTituloEMensagem()
    {
        var html = AlertasEmailPushService.ConstruirHtml("<i>Tipo</i>",
        [
            new AlertaCalculado(TipoAlerta.ContaPagarVencendo, "cp:1", "<a href=\"https://x\">Pague aqui</a>", "<b>Loja</b>",
                new DateOnly(2026, 12, 12), 10m, "info", null)
        ]);

        html.Should().NotContain("<a href").And.NotContain("<b>Loja</b>").And.NotContain("<i>Tipo</i>");
        html.Should().Contain("&lt;a href=&quot;https://x&quot;&gt;").And.Contain("&lt;b&gt;Loja&lt;/b&gt;");
        html.Should().Contain("Total: R$");
    }
}
