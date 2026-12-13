using System.Net;
using System.Net.Http.Json;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Contracts.Conciliacao;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Api.Tests.Infrastructure;

/// <summary>
/// Atalhos do fluxo único de importação de fatura. Nos testes não há serviços em segundo plano: quem
/// processa a fila é a chamada explícita a <see cref="ImportacaoFaturaExecutor.ProcessarPendentesAsync"/>.
/// </summary>
internal static class ImportacaoFaturaTestes
{
    public const string Rota = "/api/v1/faturas/importacoes";

    public static MultipartFormDataContent Formulario(byte[] conteudo, string nomeArquivo, Guid? faturaId = null, Guid? cartaoId = null, string? senha = null)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(conteudo), "arquivo", nomeArquivo } };
        if (faturaId.HasValue) form.Add(new StringContent(faturaId.Value.ToString()), "faturaId");
        if (cartaoId.HasValue) form.Add(new StringContent(cartaoId.Value.ToString()), "cartaoId");
        if (senha is not null) form.Add(new StringContent(senha), "senha");
        return form;
    }

    /// <summary>Envia o arquivo e devolve o estado inicial (202, "processando").</summary>
    public static async Task<ImportacaoFaturaResponse> EnviarAsync(HttpClient client, byte[] conteudo, string nomeArquivo,
        Guid? faturaId = null, Guid? cartaoId = null, string? senha = null)
    {
        using var form = Formulario(conteudo, nomeArquivo, faturaId, cartaoId, senha);
        var response = await client.PostAsync(Rota, form);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ImportacaoFaturaResponse>())!;
    }

    public static Task<int> ProcessarFilaAsync(CustomWebApplicationFactory factory) =>
        factory.Services.GetRequiredService<ImportacaoFaturaExecutor>().ProcessarPendentesAsync(CancellationToken.None);

    public static async Task<ImportacaoFaturaResponse> ObterAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<ImportacaoFaturaResponse>($"{Rota}/{id}"))!;

    /// <summary>Envia, processa a fila e devolve o estado final do envio.</summary>
    public static async Task<ImportacaoFaturaResponse> ImportarAsync(CustomWebApplicationFactory factory, HttpClient client, byte[] conteudo,
        string nomeArquivo, Guid? faturaId = null, Guid? cartaoId = null, string? senha = null)
    {
        var enviado = await EnviarAsync(client, conteudo, nomeArquivo, faturaId, cartaoId, senha);
        await ProcessarFilaAsync(factory);
        return await ObterAsync(client, enviado.Id);
    }

    /// <summary>Envia, processa e abre a revisão criada (falha se o envio não concluir).</summary>
    public static async Task<ConciliacaoFaturaResponse> AbrirRevisaoAsync(CustomWebApplicationFactory factory, HttpClient client, byte[] conteudo,
        string nomeArquivo, Guid? faturaId = null, Guid? cartaoId = null, string? senha = null)
    {
        var importacao = await ImportarAsync(factory, client, conteudo, nomeArquivo, faturaId, cartaoId, senha);
        importacao.Status.Should().Be(StatusImportacaoFaturaApi.Concluida, importacao.Erro?.Mensagem ?? importacao.Ambiguidade?.Mensagem);
        return (await client.GetFromJsonAsync<ConciliacaoFaturaResponse>(
            $"/api/v1/faturas/{importacao.FaturaId}/conciliacoes/{importacao.ConciliacaoId}"))!;
    }
}
