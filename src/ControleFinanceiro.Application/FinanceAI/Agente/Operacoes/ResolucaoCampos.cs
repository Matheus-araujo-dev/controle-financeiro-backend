using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>Sugestão de valor para um campo, com a explicação de onde ela veio.</summary>
public readonly record struct Padrao(Guid? Id, OrigemValor Origem);

/// <summary>
/// Resolve um campo de referência na ordem: informado → padrões (cadastro,
/// histórico) → única opção existente → pendência com as opções válidas.
/// </summary>
public sealed class ResolucaoCampos(IReferenciaResolver resolver)
{
    public const int MaximoOpcoes = 25;

    public IReferenciaResolver Resolver => resolver;

    public async Task<ItemReferencia?> ResolverAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        string campo,
        string rotulo,
        TipoReferencia tipo,
        string? perguntaSeFaltar,
        CancellationToken cancellationToken,
        params Padrao[] padroes)
    {
        var termo = dados.Texto(campo);
        if (termo is not null)
        {
            var informado = await ResolverInformadoAsync(plano, campo, tipo, termo, cancellationToken);
            if (informado is not null)
                plano.Definir(campo, rotulo, informado.Nome, informado.Id, OrigemValor.Informado);
            return informado;
        }

        var ativos = await resolver.ListarAsync(tipo, cancellationToken);
        foreach (var padrao in padroes)
        {
            if (padrao.Id is not { } id)
                continue;

            var item = ativos.FirstOrDefault(i => i.Id == id);
            if (item is null)
                continue;

            plano.Definir(campo, rotulo, item.Nome, item.Id, padrao.Origem);
            return item;
        }

        if (ativos.Count == 1)
        {
            plano.Definir(campo, rotulo, ativos[0].Nome, ativos[0].Id, OrigemValor.UnicaOpcao);
            return ativos[0];
        }

        if (perguntaSeFaltar is not null)
        {
            plano.Pendente(campo, ativos.Count == 0
                ? $"Não há {ReferenciaResolver.DescreverTipo(tipo)} ativa cadastrada. Oriente o usuário a cadastrar uma antes."
                : perguntaSeFaltar, Opcoes(ativos));
        }

        return null;
    }

    public async Task<ItemReferencia?> ResolverInformadoAsync(
        PlanoOperacao plano,
        string campo,
        TipoReferencia tipo,
        string termo,
        CancellationToken cancellationToken)
    {
        var resultado = await resolver.ResolverAsync(tipo, termo, cancellationToken);
        var descricao = ReferenciaResolver.DescreverTipo(tipo);

        switch (resultado.Status)
        {
            case StatusResolucao.Resolvida:
                return resultado.Item;

            case StatusResolucao.Ambigua:
                plano.Pendente(campo, $"'{termo}' corresponde a mais de uma {descricao}. Qual delas?", Opcoes(resultado.Candidatos));
                return null;

            case StatusResolucao.Inativa:
                plano.Pendente(campo,
                    $"A {descricao} '{resultado.Item?.Nome ?? termo}' está inativa e não pode ser usada em lançamentos. " +
                    "Reative-a no cadastro ou escolha uma opção ativa.",
                    Opcoes(resultado.Candidatos));
                return null;

            default:
                var opcoes = resultado.Candidatos.Count > 0
                    ? resultado.Candidatos
                    : await resolver.ListarAsync(tipo, cancellationToken);
                plano.Pendente(campo, resultado.Candidatos.Count > 0
                    ? $"Não encontrei {descricao} '{termo}'. Seria uma destas?"
                    : $"Não encontrei {descricao} '{termo}'. Escolha uma das opções cadastradas.", Opcoes(opcoes));
                return null;
        }
    }

    public static IReadOnlyList<OpcaoSugerida> Opcoes(IEnumerable<ItemReferencia> itens) =>
        itens.Take(MaximoOpcoes).Select(i => i.ComoOpcao()).ToList();
}
