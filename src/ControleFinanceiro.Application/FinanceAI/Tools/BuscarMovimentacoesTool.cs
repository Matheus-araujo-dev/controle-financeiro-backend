using System.Text.Json;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Movimentacoes;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Financeiro.Movimentacoes;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarMovimentacoesTool(IClock clock, MovimentacaoFinanceiraAppService movimentacoes) : IFinanceTool
{
    public string Name => "buscar_movimentacoes";
    public string Description => "Lista movimentações financeiras (transações) com detalhes, pela mesma consulta e totais do extrato da tela (entradas/saídas sem transferências; saldo por conta com elas). Use para 'extrato da conta', 'últimas movimentações', 'transações do mês', 'o que entrou/saiu na conta'. Pode filtrar por mês/ano ou período, conta bancária, tipo (entrada/saída), responsável e busca na observação, com paginação (pagina/limite até 1000). Cada item traz conta, responsável (pagador da conta a pagar, recebedor da conta a receber ou, em transferência, o responsável da conta: saída → origem, entrada → destino) e transferenciaId. Com movimentacaoId devolve o detalhe da tela (transferência: contas de origem e destino, a outra perna, responsável e podeEditar).";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "mes":  { "type": "integer", "description": "Mês (1-12); padrão: mês atual" },
            "ano":  { "type": "integer", "description": "Ano (ex: 2026); padrão: ano atual" },
            "contaBancariaId": { "type": "string", "description": "ID da conta bancária para filtrar (opcional)" },
            "tipo": { "type": "string", "description": "Filtrar por tipo: entrada ou saida (opcional)" },
            "busca": { "type": "string", "description": "Busca parcial na observação" },
            "natureza": { "type": "string", "description": "realizada ou prevista (padrão: as duas, como no extrato da tela)" },
            "responsavelId": { "type": "string", "description": "ID da pessoa responsável (mesma regra do filtro Responsável do extrato)" },
            "responsavelIds": { "type": "array", "items": { "type": "string" }, "description": "Vários responsáveis (filtro Responsável do extrato)" },
            "contaBancariaIds": { "type": "array", "items": { "type": "string" }, "description": "Várias contas bancárias (filtro Conta do extrato)" },
            "pessoaIds": { "type": "array", "items": { "type": "string" }, "description": "Contraparte: recebedor da conta a pagar ou pagador da conta a receber (filtro Pessoa do extrato)" },
            "statusCodigo": { "type": "string", "description": "Status da movimentação (ex.: CANCELADA para ver as canceladas, que ficam fora por padrão)" },
            "ordenarPor": { "type": "string", "enum": ["dataMovimentacao", "observacao", "natureza", "contaBancariaNome", "responsavelNome", "valor"], "description": "Ordenação, como as colunas do extrato (padrão dataMovimentacao)" },
            "direcao": { "type": "string", "enum": ["asc", "desc"], "description": "Direção da ordenação (padrão desc)" },
            "movimentacaoId": { "type": "string", "description": "ID de uma movimentação: devolve só o detalhe dela (ignora os outros filtros)" },
            "dataDe": { "type": "string", "description": "Data a partir de (DD/MM/YYYY ou YYYY-MM-DD); com dataAte, substitui mes/ano" },
            "dataAte": { "type": "string", "description": "Data até" },
            "pagina": { "type": "integer", "description": "Página (a partir de 1, padrão 1)" },
            "limite": { "type": "integer", "description": "Registros por página (1-1000, padrão 30)" }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        if (args.Id("movimentacaoId") is { } movimentacaoId)
            return await DetalharAsync(movimentacaoId, cancellationToken);

        var (mes, ano) = args.MesAno(DataReferencia.Hoje(clock));
        var tipoStr = args.Texto("tipo");
        var limite = Math.Min(args.Inteiro("limite", 1) ?? 30, LeituraLancamentosAgente.LimiteMaximoPagina);
        var pagina = args.Inteiro("pagina", 1) ?? 1;

        TipoMovimentacaoResponse? tipo = tipoStr?.ToLowerInvariant() switch
        {
            "entrada" => TipoMovimentacaoResponse.Entrada,
            "saida" or "saída" => TipoMovimentacaoResponse.Saida,
            _ => null
        };
        if (tipoStr is not null && tipo is null)
            throw ValidationExceptionFactory.Create("tipo", $"'{tipoStr}' não é um tipo válido. Use: entrada ou saida.");

        var naturezaStr = args.Texto("natureza");
        NaturezaMovimentacaoResponse? natureza = naturezaStr?.ToLowerInvariant() switch
        {
            "realizada" => NaturezaMovimentacaoResponse.Realizada,
            "prevista" => NaturezaMovimentacaoResponse.Prevista,
            _ => null
        };
        if (naturezaStr is not null && natureza is null)
            throw ValidationExceptionFactory.Create("natureza", $"'{naturezaStr}' não é uma natureza válida. Use: realizada ou prevista.");

        var inicio = args.Data("dataDe") ?? new DateOnly(ano, mes, 1);
        DateOnly? fim = args.Data("dataAte") ?? (args.Data("dataDe") is not null ? null : inicio.AddMonths(1).AddDays(-1));

        // Mesma consulta do extrato da tela (MovimentacaoFinanceiraAppService): canceladas fora,
        // responsável pela mesma regra, totais de entradas/saídas sem transferências e saldo por conta.
        var r = await movimentacoes.ListarAsync(new MovimentacaoListQueryRequest
        {
            Page = pagina,
            PageSize = limite,
            SortBy = args.Texto("ordenarPor") ?? "dataMovimentacao",
            SortDirection = string.Equals(args.Texto("direcao"), "asc", StringComparison.OrdinalIgnoreCase) ? SortDirection.Asc : SortDirection.Desc,
            Search = args.Texto("busca"),
            ContaBancariaIds = ListaIds(args, "contaBancariaIds", "contaBancariaId"),
            ResponsavelIds = ListaIds(args, "responsavelIds", "responsavelId"),
            PessoaIds = ListaIds(args, "pessoaIds", "pessoaId"),
            StatusCodigo = args.Texto("statusCodigo"),
            Tipo = tipo,
            Natureza = natureza,
            DataInicial = inicio,
            DataFinal = fim
        }, cancellationToken);

        var itens = r.Items.Select(x => new
        {
            id = x.Id,
            data = x.DataMovimentacao.ToString("dd/MM/yyyy"),
            tipo = x.Tipo == TipoMovimentacaoResponse.Entrada ? "Entrada" : "Saída",
            natureza = x.Natureza.ToString(),
            valor = x.Valor,
            conta = x.ContaBancariaNome,
            status = x.StatusNome,
            observacao = x.Observacao,
            responsavelId = x.ResponsavelId,
            responsavel = x.ResponsavelNome,
            transferenciaId = x.TransferenciaId,
            contaPagarId = x.ContaPagarId,
            contaReceberId = x.ContaReceberId,
            faturaCartaoId = x.FaturaCartaoId
        }).ToList();

        return JsonSerializer.Serialize(new
        {
            periodo = $"{inicio:dd/MM/yyyy} a {(fim is null ? "…" : fim.Value.ToString("dd/MM/yyyy"))}",
            totalRegistros = r.TotalItems,
            exibindo = itens.Count,
            pagina = r.Page,
            limite = r.PageSize,
            totalPaginas = r.TotalPages,
            temProximaPagina = r.Page < r.TotalPages,
            totalEntradas = r.Summary.TotalEntradas,
            totalSaidas = r.Summary.TotalSaidas,
            saldoPeriodo = r.Summary.SaldoLiquido,
            observacaoTotais = "Entradas e saídas não somam transferências entre contas (mesma regra do extrato); porContaBancaria inclui as transferências.",
            porContaBancaria = r.Summary.PorContaBancaria,
            movimentacoes = itens
        });
    }

    /// <summary>Lista de IDs (array ou um ID único no campo singular) no formato CSV do filtro da tela.</summary>
    private static string? ListaIds(ArgumentosFerramenta args, string campoLista, string campoUnico)
    {
        var ids = new List<Guid>();
        if (args.Lista(campoLista) is { } lista)
            foreach (var item in lista)
            {
                var texto = item?.GetValue<string>();
                if (!Guid.TryParse(texto, out var id))
                    throw ValidationExceptionFactory.Create(campoLista, $"'{texto}' não é um ID válido.");
                ids.Add(id);
            }
        if (args.Id(campoUnico) is { } unico) ids.Add(unico);
        return ids.Count == 0 ? null : string.Join(',', ids.Distinct());
    }

    private async Task<string> DetalharAsync(Guid id, CancellationToken cancellationToken)
    {
        var d = await movimentacoes.ObterPorIdAsync(id, cancellationToken)
            ?? throw ValidationExceptionFactory.Create("movimentacaoId", "Movimentação não encontrada.");
        return JsonSerializer.Serialize(new
        {
            id = d.Id,
            data = d.DataMovimentacao.ToString("dd/MM/yyyy"),
            tipo = d.Tipo == TipoMovimentacaoResponse.Entrada ? "Entrada" : "Saída",
            valor = d.Valor,
            natureza = d.Natureza.ToString(),
            conta = d.ContaBancariaNome,
            contaBancariaId = d.ContaBancariaId,
            status = d.StatusNome,
            observacao = d.Observacao,
            responsavelId = d.ResponsavelId,
            responsavel = d.ResponsavelNome,
            contaPagarId = d.ContaPagarId,
            contaReceberId = d.ContaReceberId,
            faturaCartaoId = d.FaturaCartaoId,
            transferenciaId = d.TransferenciaId,
            transferencia = d.TransferenciaId is null ? null : new
            {
                contaOrigemId = d.ContaBancariaOrigemId,
                contaOrigem = d.ContaBancariaOrigemNome,
                contaDestinoId = d.ContaBancariaDestinoId,
                contaDestino = d.ContaBancariaDestinoNome,
                movimentacaoVinculadaId = d.MovimentacaoVinculadaId,
                movimentacaoVinculadaConta = d.MovimentacaoVinculadaContaBancariaNome
            },
            podeEditar = d.PodeEditar,
            comoEditar = d.PodeEditar ? "editar_transferencia" : null
        });
    }
}
