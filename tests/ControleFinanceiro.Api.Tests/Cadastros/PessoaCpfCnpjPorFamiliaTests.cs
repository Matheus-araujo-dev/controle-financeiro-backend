using System.Text.Json.Nodes;
using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Cadastros;

/// <summary>
/// INT-20: o CPF/CNPJ é único por família. O índice era global: a segunda
/// família que cadastrasse o CNPJ de uma concessionária recebia erro 500.
/// </summary>
public sealed class PessoaCpfCnpjPorFamiliaTests(CustomWebApplicationFactory factory)
    : IClassFixture<CustomWebApplicationFactory>
{
    private const string Cnpj = "12.345.678/0001-90";

    private static CriarPessoaRequest Fornecedor(string nome, string? cpfCnpj = Cnpj) =>
        new(nome, PessoaTipo.Juridica, cpfCnpj, null, null, null, null);

    private AsyncServiceScope EscopoDaFamilia(Guid familiaId)
    {
        var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IAppDbContext>().DefinirWorkspaceCorrente(familiaId);
        return scope;
    }

    [Fact]
    public async Task DuasFamilias_PodemCadastrarOMesmoCnpj()
    {
        await factory.ResetDatabaseAsync();
        var familiaA = Guid.NewGuid();
        var familiaB = Guid.NewGuid();

        await using (var a = EscopoDaFamilia(familiaA))
            await a.ServiceProvider.GetRequiredService<PessoaAppService>().CriarAsync(Fornecedor("Companhia de Energia"), default);

        await using (var b = EscopoDaFamilia(familiaB))
        {
            var criada = await b.ServiceProvider.GetRequiredService<PessoaAppService>()
                .CriarAsync(Fornecedor("Energia"), default);
            criada.CpfCnpj.Should().Be("12345678000190");
        }

        await using var todas = factory.Services.CreateAsyncScope();
        var total = await todas.ServiceProvider.GetRequiredService<IAppDbContext>().Pessoas
            .IgnoreQueryFilters().CountAsync(p => p.CpfCnpj == "12345678000190");
        total.Should().Be(2);
    }

    [Fact]
    public async Task MesmaFamilia_CriarComCnpjRepetido_DevolveErroDeValidacaoNoCampo()
    {
        await factory.ResetDatabaseAsync();
        await using var scope = EscopoDaFamilia(Guid.NewGuid());
        var service = scope.ServiceProvider.GetRequiredService<PessoaAppService>();
        await service.CriarAsync(Fornecedor("Primeiro"), default);

        var acao = () => service.CriarAsync(Fornecedor("Segundo", "12345678000190"), default);

        var erro = await acao.Should().ThrowAsync<ApplicationValidationException>();
        erro.Which.Errors.Should().ContainKey("CpfCnpj");
        erro.Which.Errors["CpfCnpj"].Should().Contain("Já existe uma pessoa com este CPF/CNPJ nesta família.");
    }

    [Fact]
    public async Task MesmaFamilia_AtualizarParaCnpjDeOutraPessoa_DevolveErroDeValidacao()
    {
        await factory.ResetDatabaseAsync();
        await using var scope = EscopoDaFamilia(Guid.NewGuid());
        var service = scope.ServiceProvider.GetRequiredService<PessoaAppService>();
        await service.CriarAsync(Fornecedor("Primeiro"), default);
        var segundo = await service.CriarAsync(Fornecedor("Segundo", null), default);

        var acao = () => service.AtualizarAsync(
            segundo.Id,
            new AtualizarPessoaRequest("Segundo", PessoaTipo.Juridica, Cnpj, null, null, null, null),
            default);

        var erro = await acao.Should().ThrowAsync<ApplicationValidationException>();
        erro.Which.Errors.Should().ContainKey("CpfCnpj");
    }

    [Fact]
    public async Task Agente_CriarPessoaComCnpjRepetido_ExplicaODuplicadoEmVezDeErroTecnico()
    {
        await factory.ResetDatabaseAsync();
        var familia = Guid.NewGuid();
        await using var scope = EscopoDaFamilia(familia);
        await scope.ServiceProvider.GetRequiredService<PessoaAppService>().CriarAsync(Fornecedor("Primeiro"), default);

        var saida = await ChamarAsync(scope.ServiceProvider, familia,
            """{"acao":"criar","nome":"Segundo","tipoPessoa":"juridica","cpfCnpj":"12.345.678/0001-90"}""");

        saida["erro"]!.GetValue<string>().Should().EndWith("Já existe uma pessoa com este CPF/CNPJ nesta família.");
        saida["campo"]?.GetValue<string>().Should().Be("CpfCnpj");
        saida["codigo"]?.GetValue<string>().Should().NotBe(CodigoErroFerramenta.ErroInterno);
    }

    [Fact]
    public async Task Agente_AtualizarPessoaParaCnpjDeOutra_ExplicaODuplicado()
    {
        await factory.ResetDatabaseAsync();
        var familia = Guid.NewGuid();
        await using var scope = EscopoDaFamilia(familia);
        var service = scope.ServiceProvider.GetRequiredService<PessoaAppService>();
        await service.CriarAsync(Fornecedor("Primeiro"), default);
        var segundo = await service.CriarAsync(Fornecedor("Segundo", null), default);

        var saida = await ChamarAsync(scope.ServiceProvider, familia,
            $$"""{"acao":"atualizar","pessoaId":"{{segundo.Id}}","cpfCnpj":"12345678000190"}""");

        saida["erro"]!.GetValue<string>().Should().EndWith("Já existe uma pessoa com este CPF/CNPJ nesta família.");
        saida["campo"]?.GetValue<string>().Should().Be("CpfCnpj");
    }

    private static async Task<JsonObject> ChamarAsync(IServiceProvider services, Guid familia, string entrada)
    {
        var ferramenta = services.GetServices<IFinanceTool>().Single(t => t.Name == "gerenciar_pessoa");
        var executor = services.GetRequiredService<IExecutorFerramentas>();
        var contexto = new ToolContext(familia, Guid.NewGuid(), PapelFamilia.Administrador, "Família Teste");

        // Escrita exige confirmação: a primeira chamada valida (simulação) e só devolve
        // o resumo e o código — operação inválida já volta como erro, sem código.
        var resumo = JsonNode.Parse((await executor.ExecutarAsync(ferramenta, entrada, contexto, CancellationToken.None)).Saida)!.AsObject();
        if (resumo["status"]?.GetValue<string>() != "aguardando_confirmacao")
            return resumo;
        var confirmada = JsonNode.Parse(entrada)!.AsObject();
        confirmada["confirmacao"] = resumo["confirmacao"]!.GetValue<string>();

        // A confirmação vem em um novo turno (depois do "sim" do usuário).
        var resultado = await executor.ExecutarAsync(ferramenta, confirmada.ToJsonString(), contexto with { TurnoId = Guid.NewGuid() }, CancellationToken.None);
        return JsonNode.Parse(resultado.Saida)!.AsObject();
    }
}
