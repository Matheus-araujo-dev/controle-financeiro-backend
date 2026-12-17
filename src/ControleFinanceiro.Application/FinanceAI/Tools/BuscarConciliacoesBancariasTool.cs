using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Contracts.Conciliacao;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class BuscarConciliacoesBancariasTool(ConciliacaoAppService conciliacao) : IFinanceTool
{
    public string Name => "buscar_conciliacoes_bancarias";
    public string Description => "Consulta conciliações bancárias como a tela: sem conciliacaoId retorna a lista paginada (mais recentes primeiro), com busca pelo nome do arquivo e filtro por conta; com conciliacaoId retorna o detalhe com itens e sugestões de match.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "conciliacaoId": { "type": "string", "description": "ID da conciliação (GUID). Se informado, retorna detalhe com itens." },
            "busca": { "type": "string", "description": "Lista: trecho do nome do arquivo (sem diferenciar maiúsculas)." },
            "contaBancariaId": { "type": "string", "description": "Lista: só conciliações desta conta bancária (GUID)." },
            "pagina": { "type": "integer", "description": "Lista: página (padrão 1)." },
            "tamanhoPagina": { "type": "integer", "description": "Lista: itens por página (padrão 20, como a tela)." }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var conciliacaoIdStr = input?["conciliacaoId"]?.GetValue<string>();

        if (!string.IsNullOrWhiteSpace(conciliacaoIdStr) && Guid.TryParse(conciliacaoIdStr, out var conciliacaoId))
        {
            var detalhe = await conciliacao.ObterAsync(conciliacaoId, cancellationToken);
            if (detalhe is null)
                return JsonSerializer.Serialize(new { erro = "Conciliação bancária não encontrada." });

            var pendentes = detalhe.Itens.Where(i => i.Status == "Pendente").ToArray();
            var conciliados = detalhe.Itens.Where(i => i.Status == "Conciliado").ToArray();

            return JsonSerializer.Serialize(new
            {
                id = detalhe.Id,
                arquivo = detalhe.NomeArquivo,
                formato = detalhe.Formato,
                contaBancariaId = detalhe.ContaBancariaId,
                periodo = $"{detalhe.DataInicio:yyyy-MM-dd} a {detalhe.DataFim:yyyy-MM-dd}",
                status = detalhe.Status,
                totalItens = detalhe.TotalItens,
                itensConciliados = detalhe.ItensConciliados,
                itens = detalhe.Itens.Select(i => new
                {
                    id = i.Id,
                    data = i.Data.ToString("yyyy-MM-dd"),
                    descricao = i.Descricao,
                    valor = i.Valor,
                    documento = i.Documento,
                    status = i.Status,
                    movimentacaoVinculadaId = i.MovimentacaoVinculadaId,
                    sugestaoMovimentacaoId = i.SugestaoMovimentacaoId,
                    scoreSugestao = i.ScoreSugestao
                })
            });
        }

        Guid? contaId = Guid.TryParse(input?["contaBancariaId"]?.GetValue<string>(), out var cid) ? cid : null;
        var query = new ConciliacaoListQueryRequest
        {
            Busca = input?["busca"]?.GetValue<string>(),
            ContaBancariaId = contaId,
            Page = Inteiro(input?["pagina"]) ?? 1,
            PageSize = Inteiro(input?["tamanhoPagina"]) ?? 20
        };
        var pagina = await conciliacao.ListarPaginadoAsync(query, cancellationToken);

        if (pagina.TotalItems == 0)
            return JsonSerializer.Serialize(new { total = 0, mensagem = "Nenhuma conciliação bancária encontrada." });

        return JsonSerializer.Serialize(new
        {
            total = pagina.TotalItems,
            pagina = pagina.Page,
            tamanhoPagina = pagina.PageSize,
            totalPaginas = pagina.TotalPages,
            conciliacoes = pagina.Items.Select(c => new
            {
                contaBancariaNome = c.ContaBancariaNome,
                id = c.Id,
                arquivo = c.NomeArquivo,
                formato = c.Formato,
                contaBancariaId = c.ContaBancariaId,
                periodo = $"{c.DataInicio:yyyy-MM-dd} a {c.DataFim:yyyy-MM-dd}",
                totalItens = c.TotalItens,
                itensConciliados = c.ItensConciliados,
                status = c.Status,
                criadoEm = c.CriadoEmUtc.ToString("yyyy-MM-dd HH:mm")
            })
        });
        }

    private static int? Inteiro(JsonNode? no) =>
        no is JsonValue v && (v.TryGetValue<int>(out var i) || (v.TryGetValue<string>(out var t) && int.TryParse(t, out i))) ? i : null;
}
