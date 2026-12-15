using ControleFinanceiro.Application.Common.Lixeira;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Lote;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Exclui lançamento (conta a pagar/receber ou item de fatura) para a lixeira, ou tira o item da fatura.</summary>
public sealed class ExcluirLancamentoTool(ExclusaoLancamentoService exclusoes, ContaPagarAppService contasPagar, IClock clock)
    : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "excluir_lancamento";
    public string Description => "Exclui um lançamento para a lixeira (restaurável por 30 dias): conta a pagar, conta a receber ou item de fatura de cartão (compra no cartão = conta a pagar). " +
        "Só sem pagamento (estorne antes) e sem vínculo (plano, reembolso, conciliação). acao remover_da_fatura tira a compra da fatura aberta (e as parcelas futuras). " +
        "Para cancelar mantendo o histórico, use cancelar_lancamento.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":         { "type": "string", "enum": ["excluir", "remover_da_fatura"], "description": "excluir (padrão) ou remover_da_fatura (só conta a pagar de cartão)" },
            "tipo":         { "type": "string", "enum": ["pagar", "receber"], "description": "pagar (inclui item de fatura) ou receber" },
            "lancamentoId": { "type": "string", "description": "ID do lançamento" }
          },
          "required": ["tipo", "lancamentoId"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var id = args.IdObrigatorio("lancamentoId");
        var tipo = args.Texto("tipo");
        var acao = args.Texto("acao") ?? "excluir";
        if (acao == "remover_da_fatura")
        {
            if (tipo != "pagar")
                throw ValidationExceptionFactory.Create("tipo", "Só conta a pagar de cartão sai da fatura.");
            return await contasPagar.RemoverDaFaturaAsync(id, cancellationToken)
                ? RespostaFerramenta.Sucesso("Compra removida da fatura.", new { lancamentoId = id })
                : RespostaFerramenta.NaoEncontrado("lancamentoId", "Lançamento não encontrado.");
        }

        if (acao != "excluir")
            return RespostaFerramenta.AcaoInvalida("excluir", "remover_da_fatura");

        var encontrado = tipo switch
        {
            "pagar" => await exclusoes.ExcluirContaPagarAsync(id, cancellationToken),
            "receber" => await exclusoes.ExcluirContaReceberAsync(id, cancellationToken),
            _ => throw ValidationExceptionFactory.Create("tipo", "Tipo é obrigatório: pagar ou receber.")
        };
        return encontrado
            ? RespostaFerramenta.Sucesso("Lançamento movido para a lixeira (restaurável por 30 dias).", new { lancamentoId = id })
            : RespostaFerramenta.NaoEncontrado("lancamentoId", "Lançamento não encontrado.");
    }
}

/// <summary>Lista a lixeira (somente leitura).</summary>
public sealed class ListarLixeiraTool(LixeiraAppService lixeira) : IFinanceTool
{
    public string Name => "listar_lixeira";
    public string Description => "Lista o que está na lixeira (excluído nos últimos 30 dias), mais recente primeiro, com os dias que faltam para o expurgo definitivo. Filtra por tipo; paginado.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "tipo":          { "type": "string", "enum": ["conta_pagar", "conta_receber", "item_fatura", "pessoa", "categoria", "recorrencia"], "description": "Filtra por tipo (opcional)" },
            "pagina":        { "type": "integer", "description": "Página (padrão 1)" },
            "tamanhoPagina": { "type": "integer", "description": "Itens por página (padrão 50, máximo 200)" }
          }
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DateOnly.MinValue);
        var resposta = await lixeira.ListarAsync(args.Texto("tipo"), args.Inteiro("pagina") ?? 1,
            args.Inteiro("tamanhoPagina") ?? 50, cancellationToken);
        return AgenteJson.Serializar(new { sucesso = true, resposta.Total, resposta.Pagina, resposta.TamanhoPagina, itens = resposta.Itens });
    }
}

/// <summary>Restaura da lixeira (aceita lote via "itens").</summary>
public sealed class RestaurarDaLixeiraTool(LixeiraAppService lixeira) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "restaurar_da_lixeira";
    public string Description => "Restaura um item da lixeira (com o que saiu junto: ocorrências da recorrência, memórias de estabelecimento da pessoa, e cadastros referenciados que também estejam na lixeira). Use listar_lixeira para achar tipo e id.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "tipo": { "type": "string", "enum": ["conta_pagar", "conta_receber", "item_fatura", "pessoa", "categoria", "recorrencia"], "description": "Tipo do item (como em listar_lixeira)" },
            "id":   { "type": "string", "description": "ID do item na lixeira" }
          },
          "required": ["tipo", "id"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DateOnly.MinValue);
        var tipo = args.Texto("tipo") ?? throw ValidationExceptionFactory.Create("tipo", $"Informe o tipo: {string.Join(", ", TiposLixeira.Todos)}.");
        var id = args.IdObrigatorio("id");
        var total = await lixeira.RestaurarAsync(tipo, id, cancellationToken);
        return RespostaFerramenta.Sucesso(total > 1 ? $"Item restaurado ({total} registros com os dependentes)." : "Item restaurado.", new { id });
    }
}

/// <summary>Desfaz uma operação de escrita recente (até 60 segundos).</summary>
public sealed class DesfazerOperacaoTool(IDesfazerOperacao desfazer) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "desfazer_operacao";
    public string Description => "Desfaz por inteiro uma escrita recente (individual ou lote) pelo operacaoId devolvido nela, em até 60 segundos: criações são apagadas, alterações voltam aos valores anteriores e exclusões voltam da lixeira. Recusa se algo mudou depois.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "operacaoId": { "type": "string", "description": "operacaoId devolvido pela escrita" }
          },
          "required": ["operacaoId"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DateOnly.MinValue);
        var resultado = await desfazer.DesfazerAsync(args.IdObrigatorio("operacaoId"), cancellationToken);
        return RespostaFerramenta.Sucesso(resultado.Mensagem, new { resultado.OperacaoId, resultado.Revertidos });
    }
}
