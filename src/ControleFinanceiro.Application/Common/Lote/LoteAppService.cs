using System.Text.Json;
using System.Text.Json.Serialization;
using ControleFinanceiro.Application.Cadastros.ContasGerenciais;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Lixeira;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Cadastros.ContasGerenciais;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Lote;

namespace ControleFinanceiro.Application.Common.Lote;

/// <summary>Recursos com rota de lote (<c>POST /api/v1/{recurso}/lote</c>).</summary>
public static class RecursosLote
{
    public const string Pessoas = "pessoas";
    public const string ContasGerenciais = "contas-gerenciais";
    public const string Recorrencias = "recorrencias";
    public const string ContasPagar = "contas-pagar";
    public const string ContasReceber = "contas-receber";
}

/// <summary>
/// Lote pela API REST: traduz cada item (ação + id + dados) para a MESMA chamada de AppService da
/// operação individual e entrega ao <see cref="ExecutorLote"/> (prévia, execução e relatório).
/// </summary>
public sealed class LoteAppService(
    ExecutorLote executor,
    PessoaAppService pessoas,
    PessoaAvulsaAppService avulsas,
    ContaGerencialAppService categorias,
    RecorrenciaAppService recorrencias,
    ContaPagarAppService contasPagar,
    ContaReceberAppService contasReceber,
    ExclusaoLancamentoService exclusoes,
    LixeiraAppService lixeira)
{
    private static readonly JsonSerializerOptions Json = CriarJson();

    private static JsonSerializerOptions CriarJson()
    {
        var opcoes = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        opcoes.Converters.Add(new JsonStringEnumConverter());
        return opcoes;
    }

    private static readonly Dictionary<string, string[]> Acoes = new(StringComparer.Ordinal)
    {
        [RecursosLote.Pessoas] = ["criar", "editar", "excluir", "arquivar", "ativar", "promover"],
        [RecursosLote.ContasGerenciais] = ["criar", "editar", "excluir", "arquivar", "ativar"],
        [RecursosLote.Recorrencias] = ["pausar", "retomar", "encerrar", "excluir"],
        [RecursosLote.ContasPagar] = ["criar", "editar", "excluir", "liquidar", "cancelar", "estornar", "alterar_categoria", "remover_da_fatura"],
        [RecursosLote.ContasReceber] = ["criar", "editar", "excluir", "liquidar", "cancelar", "estornar", "alterar_categoria"],
    };

    public static IReadOnlyCollection<string> AcoesDe(string recurso) => Acoes.TryGetValue(recurso, out var a) ? a : [];

    public async Task<LoteResponse> ExecutarAsync(string recurso, LoteRequest request, bool simular, CancellationToken cancellationToken)
    {
        if (!Acoes.ContainsKey(recurso))
            throw new KeyNotFoundException("Recurso sem operação em lote.");
        var itens = request.Itens ?? [];
        var resultado = await executor.SimularOuExecutarAsync(
            itens, (item, ct) => ExecutarItemAsync(recurso, item, ct), simular, request.Atomico == true, cancellationToken);
        return Mapear(resultado);
    }

    public async Task<LoteResponse> RestaurarAsync(RestaurarLixeiraRequest request, bool simular, CancellationToken cancellationToken)
    {
        var resultado = await executor.SimularOuExecutarAsync(
            request.Itens ?? [],
            async (item, ct) =>
            {
                var total = await lixeira.RestaurarAsync(item.Tipo, item.Id, ct);
                return ResultadoItem.Sucesso(item.Id, total > 1 ? $"{total} registros restaurados (com os dependentes)" : null);
            },
            simular,
            request.Atomico == true,
            cancellationToken);
        return Mapear(resultado);
    }

    public static LoteResponse Mapear(ResultadoLote r) => new(
        r.OperacaoId, r.Simulado, r.Atomico, r.Total, r.Ok, r.Recusados, r.Erros,
        r.Itens.Select(i => new ItemLoteResponse(i.Indice, i.Status, i.Id, i.Motivo, i.Detalhe)).ToList());

    private async Task<ResultadoItem> ExecutarItemAsync(string recurso, ItemLoteRequest item, CancellationToken ct)
    {
        var acao = item.Acao?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!Acoes[recurso].Contains(acao))
            return ResultadoItem.Recusado($"Ação '{item.Acao}' inválida. Use: {string.Join(", ", Acoes[recurso])}.");

        return recurso switch
        {
            RecursosLote.Pessoas => await PessoaAsync(acao, item, ct),
            RecursosLote.ContasGerenciais => await CategoriaAsync(acao, item, ct),
            RecursosLote.Recorrencias => await RecorrenciaAsync(acao, item, ct),
            RecursosLote.ContasPagar => await ContaPagarAsync(acao, item, ct),
            _ => await ContaReceberAsync(acao, item, ct)
        };
    }

    private static Guid Id(ItemLoteRequest item) =>
        item.Id is { } id && id != Guid.Empty ? id : throw ValidationExceptionFactory.Create("id", "Informe o id do registro.");

    private static T Dados<T>(ItemLoteRequest item)
    {
        if (item.Dados is not { ValueKind: JsonValueKind.Object } dados)
            throw ValidationExceptionFactory.Create("dados", "Informe os dados do item.");
        try
        {
            return dados.Deserialize<T>(Json) ?? throw ValidationExceptionFactory.Create("dados", "Dados do item inválidos.");
        }
        catch (JsonException ex)
        {
            throw ValidationExceptionFactory.Create("dados", $"Dados do item inválidos: {ex.Message}");
        }
    }

    private static T? DadosOpcionais<T>(ItemLoteRequest item) where T : class =>
        item.Dados is { ValueKind: JsonValueKind.Object } ? Dados<T>(item) : null;

    private static ResultadoItem Encontrado(object? resposta, Guid id) =>
        resposta is null or false ? ResultadoItem.Recusado("Registro não encontrado.", id) : ResultadoItem.Sucesso(id);

    private static Guid CategoriaInformada(ItemLoteRequest item)
    {
        var dados = Dados<AlterarCategoriaDados>(item);
        return dados.ContaGerencialId is { } c && c != Guid.Empty
            ? c
            : throw ValidationExceptionFactory.Create("contaGerencialId", "Informe a nova categoria (contaGerencialId).");
    }

    private sealed record AlterarCategoriaDados(Guid? ContaGerencialId);

    private async Task<ResultadoItem> PessoaAsync(string acao, ItemLoteRequest item, CancellationToken ct)
    {
        switch (acao)
        {
            case "criar":
                return ResultadoItem.Sucesso((await pessoas.CriarAsync(Dados<CriarPessoaRequest>(item), ct)).Id);
            case "editar":
                return Encontrado(await pessoas.AtualizarAsync(Id(item), Dados<AtualizarPessoaRequest>(item), ct), Id(item));
            case "excluir":
                var exclusao = await pessoas.ExcluirComDetalheAsync(Id(item), ct);
                return exclusao.Encontrada
                    ? ResultadoItem.Sucesso(Id(item), exclusao.Detalhe)
                    : ResultadoItem.Recusado("Registro não encontrado.", Id(item));
            case "arquivar":
                return Encontrado(await pessoas.DefinirAtivacaoAsync(Id(item), false, ct), Id(item));
            case "promover":
                return Encontrado(await avulsas.PromoverAsync(Id(item), ct), Id(item));
            default:
                return Encontrado(await pessoas.DefinirAtivacaoAsync(Id(item), true, ct), Id(item));
        }
    }

    private async Task<ResultadoItem> CategoriaAsync(string acao, ItemLoteRequest item, CancellationToken ct)
    {
        switch (acao)
        {
            case "criar":
                return ResultadoItem.Sucesso((await categorias.CriarAsync(Dados<CriarContaGerencialRequest>(item), ct)).Id);
            case "editar":
                return Encontrado(await categorias.AtualizarAsync(Id(item), Dados<AtualizarContaGerencialRequest>(item), ct), Id(item));
            case "excluir":
                return Encontrado(await exclusoes.ExcluirCategoriaAsync(Id(item), ct), Id(item));
            default:
                var atual = await categorias.ObterPorIdAsync(Id(item), ct);
                if (atual is null)
                    return ResultadoItem.Recusado("Registro não encontrado.", Id(item));
                var request = new AtualizarContaGerencialRequest(atual.Codigo, atual.Descricao, atual.Tipo, atual.ContaPaiId,
                    atual.MembroPadraoId, acao == "ativar", atual.EhPadraoRecebimentoFaturaCartao, atual.ContaGerencialContrariaId);
                return Encontrado(await categorias.AtualizarAsync(atual.Id, request, ct), atual.Id);
        }
    }

    private async Task<ResultadoItem> RecorrenciaAsync(string acao, ItemLoteRequest item, CancellationToken ct)
    {
        var id = Id(item);
        switch (acao)
        {
            case "pausar":
                await recorrencias.PausarAsync(id, ct);
                return ResultadoItem.Sucesso(id);
            case "retomar":
                await recorrencias.RetomarAsync(id, ct);
                return ResultadoItem.Sucesso(id);
            case "encerrar":
                await recorrencias.EncerrarAsync(id, ct);
                return ResultadoItem.Sucesso(id);
            default:
                var ocorrencias = await exclusoes.ExcluirRecorrenciaAsync(id, ct);
                return ocorrencias is null
                    ? ResultadoItem.Recusado("Registro não encontrado.", id)
                    : ResultadoItem.Sucesso(id, ocorrencias > 0 ? $"{ocorrencias} ocorrência(s) futura(s) foram junto para a lixeira" : null);
        }
    }

    private async Task<ResultadoItem> ContaPagarAsync(string acao, ItemLoteRequest item, CancellationToken ct)
    {
        switch (acao)
        {
            case "criar":
                // Criação manual, como o formulário da tela: passa pelo aviso de duplicata (item recusado
                // com a mensagem do 409; o item com criarMesmoAssim=true cria).
                return ResultadoItem.Sucesso((await contasPagar.CriarAsync(Dados<CriarContaPagarRequest>(item), (string?)null, ct)).Id);
            case "editar":
                return Encontrado(await contasPagar.AtualizarAsync(Id(item), Dados<AtualizarContaPagarRequest>(item), ct), Id(item));
            case "excluir":
                return Encontrado(await exclusoes.ExcluirContaPagarAsync(Id(item), ct), Id(item));
            case "liquidar":
                return Encontrado(await contasPagar.LiquidarAsync(Id(item), Dados<LiquidarContaPagarRequest>(item), ct), Id(item));
            case "cancelar":
                return Encontrado(await contasPagar.CancelarAsync(Id(item), DadosOpcionais<CancelarContaPagarRequest>(item), ct), Id(item));
            case "estornar":
                return Encontrado(await contasPagar.EstornarAsync(Id(item), ct), Id(item));
            case "remover_da_fatura":
                return Encontrado(await contasPagar.RemoverDaFaturaAsync(Id(item), ct), Id(item));
            default:
                var categoria = CategoriaInformada(item);
                var p = await contasPagar.ObterPorIdAsync(Id(item), ct);
                if (p is null)
                    return ResultadoItem.Recusado("Registro não encontrado.", Id(item));
                var request = new AtualizarContaPagarRequest(
                    p.Id, p.NumeroDocumento, p.DataEmissao, p.PagadorId, p.RecebedorId, p.DataVencimento, p.FormaPagamentoId,
                    p.CartaoId, p.ContaBancariaId, p.DataLiquidacao, p.ValorOriginal, p.ValorDesconto, p.ValorJuros, p.ValorMulta,
                    p.QuantidadeParcelas, p.Descricao, p.Observacao, [new RateioRequest(categoria, p.ValorLiquido)], null,
                    DataCompra: p.CartaoId is null ? null : p.DataCompra);
                return Encontrado(await contasPagar.AtualizarAsync(p.Id, request, ct), p.Id);
        }
    }

    private async Task<ResultadoItem> ContaReceberAsync(string acao, ItemLoteRequest item, CancellationToken ct)
    {
        switch (acao)
        {
            case "criar":
                return ResultadoItem.Sucesso((await contasReceber.CriarAsync(Dados<CriarContaReceberRequest>(item), (string?)null, ct)).Id);
            case "editar":
                return Encontrado(await contasReceber.AtualizarAsync(Id(item), Dados<AtualizarContaReceberRequest>(item), ct), Id(item));
            case "excluir":
                return Encontrado(await exclusoes.ExcluirContaReceberAsync(Id(item), ct), Id(item));
            case "liquidar":
                return Encontrado(await contasReceber.LiquidarAsync(Id(item), Dados<LiquidarContaReceberRequest>(item), ct), Id(item));
            case "cancelar":
                return Encontrado(await contasReceber.CancelarAsync(Id(item), DadosOpcionais<CancelarContaReceberRequest>(item), ct), Id(item));
            case "estornar":
                return Encontrado(await contasReceber.EstornarAsync(Id(item), ct), Id(item));
            default:
                var categoria = CategoriaInformada(item);
                var r = await contasReceber.ObterPorIdAsync(Id(item), ct);
                if (r is null)
                    return ResultadoItem.Recusado("Registro não encontrado.", Id(item));
                var request = new AtualizarContaReceberRequest(
                    r.Id, r.NumeroDocumento, r.DataEmissao, r.RecebedorId, r.PagadorId, r.DataVencimento, r.FormaPagamentoId,
                    r.CartaoId, r.ContaBancariaId, r.DataLiquidacao, r.ValorOriginal, r.ValorDesconto, r.ValorJuros, r.ValorMulta,
                    r.QuantidadeParcelas, r.Descricao, r.Observacao, [new RateioRequest(categoria, r.ValorLiquido)], null);
                return Encontrado(await contasReceber.AtualizarAsync(r.Id, request, ct), r.Id);
        }
    }
}
