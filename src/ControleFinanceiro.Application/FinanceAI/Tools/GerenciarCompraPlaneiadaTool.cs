using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.PlanejamentoCompras;
using ControleFinanceiro.Contracts.PlanejamentoCompras;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Adaptador do agente para compras planejadas: delega ao <see cref="PlanejamentoCompraAppService"/>
/// (ARQ-01) — mesmas validações de categoria/pagador e as transições de status do agregado.
/// </summary>
public sealed class GerenciarCompraPlaneiadaTool(PlanejamentoCompraAppService compras, IAppDbContext db, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    private static readonly Dictionary<string, string> StatusPorAcao = new(StringComparer.Ordinal)
    {
        ["comprar"] = "Comprada",
        ["cancelar"] = "Cancelada",
        ["reverter"] = "Planejada"
    };

    public string Name => "gerenciar_compra_planejada";
    public string Description => "Gerencia compras planejadas: listar, criar, atualizar, realizar, marcar como comprada, cancelar ou reverter para planejada. 'realizar' é a ação da tela que gera o lançamento (conta a pagar) de verdade, com data/recebedor/forma/cartão/conta/parcelas/valor real; 'comprar' só muda o status para Comprada, sem gerar lançamento. Na atualização, campo omitido mantém o atual e null ou \"\" limpa descricao, dataDesejada, quantidadeParcelasDesejada, link e observacao.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":                        { "type": "string",  "enum": ["listar", "criar", "atualizar", "realizar", "comprar", "cancelar", "reverter"], "description": "Ação a executar. 'realizar' gera o lançamento; 'comprar' só muda o status." },
            "compraId":                    { "type": "string",  "description": "ID da compra (obrigatório para atualizar/realizar/comprar/cancelar/reverter)" },
            "titulo":                      { "type": "string",  "description": "Título da compra" },
            "descricao":                   { "type": "string",  "description": "Descrição (opcional)" },
            "valorEstimado":               { "type": "number",  "description": "Valor estimado em reais" },
            "dataDesejada":                { "type": "string",  "description": "Data desejada YYYY-MM-DD (opcional)" },
            "prioridade":                  { "type": "string",  "enum": ["baixa", "media", "alta"], "description": "Prioridade (padrão: media)" },
            "parcelavel":                  { "type": "boolean", "description": "Se pode ser parcelado (padrão: false)" },
            "quantidadeParcelasDesejada":  { "type": "integer", "description": "Número de parcelas desejadas (>=2, se parcelável)" },
            "contaGerencialId":            { "type": "string",  "description": "ID da categoria de despesa (obrigatório para criar)" },
            "pagadorId":                   { "type": "string",  "description": "ID da pessoa pagadora (obrigatório para criar)" },
            "link":                        { "type": "string",  "description": "URL do produto (opcional)" },
            "observacao":                  { "type": "string",  "description": "Observação (opcional; em 'realizar', padrão: observação da compra)" },
            "dataCompra":                  { "type": "string",  "description": "Realizar: data da compra YYYY-MM-DD (padrão: hoje)" },
            "dataVencimento":              { "type": "string",  "description": "Realizar: vencimento YYYY-MM-DD (obrigatório se a forma não baixa automaticamente e não é cartão)" },
            "recebedorId":                 { "type": "string",  "description": "Realizar: recebedor/fornecedor (nome ou ID, obrigatório)" },
            "formaPagamentoId":            { "type": "string",  "description": "Realizar: forma de pagamento (nome ou ID, obrigatório)" },
            "cartaoId":                    { "type": "string",  "description": "Realizar: cartão (nome/final ou ID), se a forma é cartão" },
            "contaBancariaId":             { "type": "string",  "description": "Realizar: conta bancária (nome ou ID), se houver" },
            "quantidadeParcelas":          { "type": "integer", "description": "Realizar: parcelas (padrão: parcelas desejadas da compra ou 1; >1 exige compra parcelável)" },
            "numeroDocumento":             { "type": "string",  "description": "Realizar: número do documento (opcional)" },
            "valorCompra":                 { "type": "number",  "description": "Realizar: valor real da compra (padrão: valor estimado)" }
          },
          "required": ["acao"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var acao = args.Texto("acao");
        return acao switch
        {
            "listar" => await ListarAsync(cancellationToken),
            "criar" => await CriarAsync(args, cancellationToken),
            "atualizar" => await AtualizarAsync(args, cancellationToken),
            "realizar" => await RealizarAsync(args, cancellationToken),
            "comprar" or "cancelar" or "reverter" => Resultado(
                await compras.AlterarStatusAsync(args.IdObrigatorio("compraId"), StatusPorAcao[acao], cancellationToken),
                c => acao switch
                {
                    "comprar" => $"Compra '{c.Titulo}' marcada como comprada.",
                    "cancelar" => $"Compra '{c.Titulo}' cancelada.",
                    _ => $"Compra '{c.Titulo}' revertida para planejada."
                }),
            _ => RespostaFerramenta.AcaoInvalida("listar", "criar", "atualizar", "realizar", "comprar", "cancelar", "reverter")
        };
    }

    private async Task<string> ListarAsync(CancellationToken ct)
    {
        var lista = await compras.ListarAsync(
            new CompraPlanejadaListQueryRequest { PageSize = 200, SortDirection = Contracts.Common.SortDirection.Desc },
            ct);

        return AgenteJson.Serializar(new
        {
            total = lista.TotalItems,
            compras = lista.Items.Select(c => new
            {
                id = c.Id,
                titulo = c.Titulo,
                valorEstimado = c.ValorEstimado,
                dataDesejada = c.DataDesejada?.ToString("yyyy-MM-dd"),
                prioridade = c.Prioridade,
                status = c.Status,
                parcelavel = c.Parcelavel,
                parcelas = c.QuantidadeParcelasDesejada
            })
        });
    }

    private async Task<string> CriarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var compra = await compras.CriarAsync(new CriarCompraPlanejadaRequest(
            args.TextoObrigatorio("titulo", "Título é obrigatório."),
            args.Texto("descricao"),
            args.Decimal("valorEstimado") ?? 0m,
            args.Data("dataDesejada"),
            args.Texto("prioridade") ?? "Media",
            "Planejada",
            args.Booleano("parcelavel") ?? false,
            args.Inteiro("quantidadeParcelasDesejada"),
            args.IdObrigatorio("contaGerencialId"),
            args.IdObrigatorio("pagadorId"),
            args.Texto("link"),
            args.Texto("observacao")), ct);

        return RespostaFerramenta.Sucesso(
            $"Compra planejada '{compra.Titulo}' (R$ {compra.ValorEstimado:N2}) criada com sucesso.",
            new { compraId = compra.Id });
    }

    private async Task<string> AtualizarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("compraId");
        var atual = await compras.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("compraId", "Compra planejada não encontrada.");

        var compra = await compras.AtualizarAsync(id, new AtualizarCompraPlanejadaRequest(
            args.Texto("titulo") ?? atual.Titulo,
            args.Presente("descricao") ? args.Texto("descricao") : atual.Descricao,
            args.Decimal("valorEstimado") ?? atual.ValorEstimado,
            args.Presente("dataDesejada") ? args.Data("dataDesejada") : atual.DataDesejada,
            args.Texto("prioridade") ?? atual.Prioridade,
            atual.Status,
            args.Booleano("parcelavel") ?? atual.Parcelavel,
            args.Presente("quantidadeParcelasDesejada") ? args.Inteiro("quantidadeParcelasDesejada") : atual.QuantidadeParcelasDesejada,
            args.Id("contaGerencialId") ?? atual.ContaGerencialId,
            args.Id("pagadorId") ?? atual.PagadorId,
            args.Presente("link") ? args.Texto("link") : atual.Link,
            args.Presente("observacao") ? args.Texto("observacao") : atual.Observacao), ct);

        return Resultado(compra, c => $"Compra planejada '{c.Titulo}' atualizada com sucesso.");
    }

    /// <summary>
    /// Realiza a compra igual à tela: delega ao <see cref="PlanejamentoCompraAppService.RealizarAsync"/>,
    /// que gera a conta a pagar (parcelas, cartão/fatura, baixa automática) e marca a compra
    /// como comprada — mesmos bloqueios (já realizada/cancelada, não parcelável, forma/vencimento).
    /// </summary>
    private async Task<string> RealizarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("compraId");
        var atual = await compras.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("compraId", "Compra planejada não encontrada.");

        var compra = await compras.RealizarAsync(id, new RealizarCompraPlanejadaRequest(
            args.Data("dataCompra") ?? DataReferencia.Hoje(clock),
            args.Data("dataVencimento"),
            args.IdObrigatorio("recebedorId"),
            args.IdObrigatorio("formaPagamentoId"),
            args.Id("cartaoId"),
            args.Id("contaBancariaId"),
            args.Inteiro("quantidadeParcelas") ?? atual.QuantidadeParcelasDesejada ?? 1,
            args.Texto("numeroDocumento"),
            args.Texto("descricao"),
            args.Texto("observacao"),
            args.Decimal("valorCompra")), ct);

        if (compra is null)
            return RespostaFerramenta.NaoEncontrado("compraId", "Compra planejada não encontrada.");

        // O detalhe esconde o lançamento gerado quando é compra no cartão; aqui ele é o resultado.
        var contaPagarGeradaId = await db.ComprasPlanejadas.AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => c.ContaPagarGeradaId)
            .SingleOrDefaultAsync(ct);

        return RespostaFerramenta.Sucesso(
            $"Compra planejada '{compra.Titulo}' realizada: lançamento gerado (R$ {args.Decimal("valorCompra") ?? compra.ValorEstimado:N2}).",
            new { compraId = compra.Id, contaPagarGeradaId, status = compra.Status });
    }

    private static string Resultado(CompraPlanejadaDetalheResponse? compra, Func<CompraPlanejadaDetalheResponse, string> mensagem) =>
        compra is null
            ? RespostaFerramenta.NaoEncontrado("compraId", "Compra planejada não encontrada.")
            : RespostaFerramenta.Sucesso(mensagem(compra), new { compraId = compra.Id });
}
