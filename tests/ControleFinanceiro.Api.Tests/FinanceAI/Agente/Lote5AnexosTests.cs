using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.FinanceAI.Agente;

/// <summary>
/// Lote 5 da paridade MCP × telas (anexos): anexar/baixar/excluir pelo mesmo
/// AnexoAppService da tela, com arquivo em base64 (MCP) e download como arquivo gerado.
/// </summary>
public sealed class Lote5AnexosTests(CustomWebApplicationFactory factory) : AgenteTestBase(factory)
{
    // Baixar devolve arquivo gerado: o contexto precisa do IAgentFileService,
    // como o chat/MCP montam (AgenteTestBase.Contexto não o inclui).
    private async Task<JsonObject> ChamarComArquivosAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var tool = services.GetServices<IFinanceTool>().Single(t => t.Name == ferramenta);
        var executor = services.GetRequiredService<IExecutorFerramentas>();
        var entrada = argumentos as string ?? JsonSerializer.Serialize(argumentos);
        var contexto = Contexto() with { FileService = services.GetRequiredService<IAgentFileService>() };
        var resultado = await executor.ExecutarAsync(tool, entrada, contexto, CancellationToken.None);
        return JsonNode.Parse(resultado.Saida)!.AsObject();
    }

    private async Task<JsonObject> ConfirmarGenericoAsync(IServiceProvider services, string ferramenta, object argumentos)
    {
        var resumo = await ChamarComArquivosAsync(services, ferramenta, argumentos);
        Status(resumo).Should().Be("aguardando_confirmacao", resumo.ToJsonString());
        var comCodigo = JsonSerializer.SerializeToNode(argumentos)!.AsObject();
        comCodigo["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();
        return await ChamarComArquivosAsync(services, ferramenta, comCodigo.ToJsonString());
    }

    [Fact]
    public async Task AnexarBaixarExcluir_ComBase64()
    {
        var (scope, _) = await PrepararAsync();
        await using var _scope = scope;
        var services = scope.ServiceProvider;
        var vencimento = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(1).ToString("dd/MM/yyyy");
        var lancamento = await ConfirmarAsync(services, "criar_lancamento", new
        {
            descricao = "Compra com comprovante",
            valor = 80m,
            vencimento,
            recebedor = "Fornecedor Fase 3",
            pagador = "Cliente Fase 3",
            categoria = "Despesa Operacional",
            formaPagamento = "Pix manual"
        });
        var contaId = lancamento["resultado"]!["id"]!.GetValue<string>();

        var pdf = Encoding.UTF8.GetBytes("%PDF-1.4 comprovante de teste");
        var anexado = await ConfirmarGenericoAsync(services, "gerenciar_anexos", new
        {
            acao = "anexar",
            tipoEntidade = "contas-pagar",
            entidadeId = contaId,
            arquivoBase64 = Convert.ToBase64String(pdf),
            nomeArquivo = "comprovante.pdf"
        });
        anexado["sucesso"]!.GetValue<bool>().Should().BeTrue(anexado.ToJsonString());
        var anexoId = anexado["anexo"]!["id"]!.GetValue<string>();

        var lista = await ChamarAsync(services, "buscar_anexos", new { tipoEntidade = "contas-pagar", entidadeId = contaId });
        lista["totalAnexos"]!.GetValue<int>().Should().Be(1, lista.ToJsonString());

        var baixado = await ConfirmarGenericoAsync(services, "gerenciar_anexos", new { acao = "baixar", anexoId });
        baixado["sucesso"]!.GetValue<bool>().Should().BeTrue(baixado.ToJsonString());
        baixado["arquivo"]!["nome"]!.GetValue<string>().Should().Be("comprovante.pdf");

        var excluido = await ConfirmarGenericoAsync(services, "gerenciar_anexos", new
        {
            acao = "excluir",
            tipoEntidade = "contas-pagar",
            entidadeId = contaId,
            anexoId
        });
        excluido["sucesso"]!.GetValue<bool>().Should().BeTrue(excluido.ToJsonString());

        var listaFinal = await ChamarAsync(services, "buscar_anexos", new { tipoEntidade = "contas-pagar", entidadeId = contaId });
        listaFinal["totalAnexos"]!.GetValue<int>().Should().Be(0);
    }

    [Fact]
    public async Task Anexar_TipoNaoPermitido_ErroDaTela()
    {
        var (scope, f) = await PrepararAsync();
        await using var _scope = scope;
        var services = scope.ServiceProvider;

        var resposta = await ConfirmarGenericoAsync(services, "gerenciar_anexos", new
        {
            acao = "anexar",
            tipoEntidade = "compras-planejadas",
            entidadeId = Guid.NewGuid().ToString(),
            arquivoBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("MZ executavel")),
            nomeArquivo = "virus.exe"
        });
        resposta.ToJsonString().Should().Contain("nao permitido");
        _ = f;
    }
}
