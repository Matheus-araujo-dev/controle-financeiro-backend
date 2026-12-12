using ControleFinanceiro.Api.Configuration;
using ControleFinanceiro.Api.Filters;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ControleFinanceiro.Api.Tests.Importacoes;

/// <summary>SEG-28: sem segredo, o webhook só é aceito em Development e Testing.</summary>
public sealed class WebhookSemSegredoTests
{
    [Theory]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    [InlineData("Homologacao", false)]
    [InlineData("Development", true)]
    [InlineData("Testing", true)]
    public async Task SemSegredo_SoPassaEmDesenvolvimentoOuTeste(string ambiente, bool deveProsseguir)
    {
        var filtro = new ValidateWebhookSignatureFilter(
            Options.Create(new WhatsappWebhookOptions()),
            new Ambiente { EnvironmentName = ambiente },
            NullLogger<ValidateWebhookSignatureFilter>.Instance);
        var acao = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var contexto = new ResourceExecutingContext(acao, [], []);
        var prosseguiu = false;

        await filtro.OnResourceExecutionAsync(contexto, () =>
        {
            prosseguiu = true;
            return Task.FromResult(new ResourceExecutedContext(acao, []));
        });

        prosseguiu.Should().Be(deveProsseguir);
        if (!deveProsseguir)
            contexto.Result.Should().BeOfType<UnauthorizedObjectResult>();
    }

    private sealed class Ambiente : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "ControleFinanceiro.Api.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
