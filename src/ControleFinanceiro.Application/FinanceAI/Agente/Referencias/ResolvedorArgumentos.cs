using System.Text.Json.Nodes;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Referencias;

public sealed record ReferenciaResolvidaInfo(string Campo, string Termo, string Id, string Nome);

public sealed record ResultadoResolucaoArgumentos(
    IReadOnlyList<ReferenciaResolvidaInfo> Resolvidas,
    IReadOnlyList<PendenciaCampo> Pendencias,
    bool Ambiguo);

/// <summary>
/// Permite que qualquer ferramenta receba nomes onde o schema pede IDs:
/// percorre a entrada (inclusive objetos aninhados e listas) e troca, nos
/// campos conhecidos, o nome pelo ID cadastrado. GUIDs passam intactos.
/// </summary>
public sealed class ResolvedorArgumentos(IReferenciaResolver resolver)
{
    // "contaOrigemId"/"contaDestinoId" ficam de fora de propósito: no reembolso
    // "contaOrigemId" é uma conta a pagar, não uma conta bancária.
    public static readonly IReadOnlyDictionary<string, TipoReferencia> CamposConhecidos =
        new Dictionary<string, TipoReferencia>(StringComparer.OrdinalIgnoreCase)
        {
            ["contaGerencialId"] = TipoReferencia.Categoria,
            ["categoriaId"] = TipoReferencia.Categoria,
            ["contaPaiId"] = TipoReferencia.Categoria,
            ["contaGerencialDespesaId"] = TipoReferencia.CategoriaDespesa,
            ["contaGerencialReceitaId"] = TipoReferencia.CategoriaReceita,
            ["pagadorId"] = TipoReferencia.Pessoa,
            ["recebedorId"] = TipoReferencia.Pessoa,
            ["pessoaId"] = TipoReferencia.Pessoa,
            ["destinoPessoaId"] = TipoReferencia.Pessoa,
            ["membroId"] = TipoReferencia.Pessoa,
            ["membroPadraoId"] = TipoReferencia.Pessoa,
            ["recebedorFaturaId"] = TipoReferencia.Pessoa,
            ["pagadorFaturaId"] = TipoReferencia.Pessoa,
            ["pagadoresIds"] = TipoReferencia.Pessoa,
            ["contaBancariaId"] = TipoReferencia.ContaBancaria,
            ["contaBancariaPagamentoId"] = TipoReferencia.ContaBancaria,
            ["contaBancariaPagamentoPadraoId"] = TipoReferencia.ContaBancaria,
            ["cartaoId"] = TipoReferencia.Cartao,
            ["cartaoIds"] = TipoReferencia.Cartao,
            ["formaPagamentoId"] = TipoReferencia.FormaPagamento,
            ["contaGerencialContrariaId"] = TipoReferencia.Categoria,
            ["recebedorPadraoFaturaId"] = TipoReferencia.Pessoa,
            ["pagadorPadraoId"] = TipoReferencia.Pessoa,
            ["formaPagamentoPadraoFaturaId"] = TipoReferencia.FormaPagamento
        };

    /// <summary>
    /// Campos que identificam o próprio cadastro (gerenciar/ativar/excluir) ou filtram busca
    /// histórica: neles o inativo resolve pelo nome. Nos campos de lançamento
    /// (pagadorId, recebedorId, contaGerencialId etc.) o inativo é recusado.
    /// </summary>
    private static readonly HashSet<string> CamposIdentidade = new(StringComparer.OrdinalIgnoreCase)
    {
        "pessoaId", "categoriaId", "contaBancariaId", "cartaoId", "formaPagamentoId"
    };

    public async Task<ResultadoResolucaoArgumentos> ResolverAsync(JsonObject entrada, CancellationToken cancellationToken)
    {
        var resolvidas = new List<ReferenciaResolvidaInfo>();
        var pendencias = new List<PendenciaCampo>();
        var ambiguo = false;

        async Task<string?> ResolverTermoAsync(string caminho, TipoReferencia tipo, string termo, bool permitirInativo)
        {
            if (string.IsNullOrWhiteSpace(termo) || Guid.TryParse(termo, out _))
                return null;

            var resultado = await resolver.ResolverAsync(tipo, termo, cancellationToken, permitirInativo);
            if (resultado is { Status: StatusResolucao.Resolvida, Item: not null })
            {
                resolvidas.Add(new ReferenciaResolvidaInfo(caminho, termo, resultado.Item.Id.ToString(), resultado.Item.Nome));
                return resultado.Item.Id.ToString();
            }

            var descricao = ReferenciaResolver.DescreverTipo(tipo);
            ambiguo |= resultado.Status == StatusResolucao.Ambigua;
            pendencias.Add(new PendenciaCampo(
                caminho,
                resultado.Status == StatusResolucao.Ambigua
                    ? $"'{termo}' corresponde a mais de uma {descricao}. Pergunte ao usuário qual delas."
                    : resultado.Status == StatusResolucao.Inativa
                        ? $"A {descricao} '{resultado.Item?.Nome ?? termo}' está inativa e não pode ser usada em lançamentos. " +
                          "Pergunte ao usuário se quer reativá-la no cadastro ou usar outra opção ativa."
                        : resultado.Candidatos.Count > 0
                            ? $"Nenhuma {descricao} chamada '{termo}'. Talvez seja uma destas."
                            : $"Nenhuma {descricao} chamada '{termo}'. Consulte carregar_contexto para ver as opções.",
                resultado.Candidatos.Select(c => c.ComoOpcao()).ToList()));
            return null;
        }

        async Task PercorrerAsync(JsonNode? no, string caminho)
        {
            switch (no)
            {
                case JsonObject obj:
                    foreach (var (chave, valor) in obj.ToList())
                    {
                        var caminhoFilho = caminho.Length == 0 ? chave : $"{caminho}.{chave}";
                        if (CamposConhecidos.TryGetValue(chave, out var tipo))
                        {
                            if (valor is JsonValue v && v.TryGetValue<string>(out var termo))
                            {
                                var id = await ResolverTermoAsync(caminhoFilho, tipo, termo, CamposIdentidade.Contains(chave));
                                if (id is not null) obj[chave] = id;
                            }
                            else if (valor is JsonArray lista)
                            {
                                for (var i = 0; i < lista.Count; i++)
                                {
                                    if (lista[i] is JsonValue item && item.TryGetValue<string>(out var termoItem))
                                    {
                                        var id = await ResolverTermoAsync($"{caminhoFilho}[{i}]", tipo, termoItem, CamposIdentidade.Contains(chave));
                                        if (id is not null) lista[i] = id;
                                    }
                                }
                            }

                            continue;
                        }

                        await PercorrerAsync(valor, caminhoFilho);
                    }

                    break;

                case JsonArray arr:
                    for (var i = 0; i < arr.Count; i++)
                        await PercorrerAsync(arr[i], $"{caminho}[{i}]");
                    break;
            }
        }

        await PercorrerAsync(entrada, string.Empty);
        return new ResultadoResolucaoArgumentos(resolvidas, pendencias, ambiguo);
    }
}
