using StatusFaturaCartao = ControleFinanceiro.Domain.Financeiro.StatusFaturaCartao;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Adaptador do agente para criar o lançamento de um item de fatura sem correspondência (ARQ-01):
/// os nomes são resolvidos pelo mesmo <see cref="IReferenciaResolver"/> do executor (com aviso de
/// ambiguidade, em vez de pegar o primeiro "Contains"), o recebedor novo é cadastrado pelo
/// <see cref="PessoaAppService"/> e o lançamento é criado pelo <see cref="CriarItemFaturaAppService"/>.
/// Erros de regra sobem para o executor, que os classifica pelo tipo (CC-03).
/// </summary>
public sealed class CriarItemConciliacaoTool(
    IAppDbContext db,
    CriarItemFaturaAppService criarItem,
    ConciliacaoFaturaAppService conciliacao,
    PessoaAvulsaAppService avulsas,
    IReferenciaResolver referencias,
    IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "criar_item_conciliacao";
    public string Description => "Cria um novo lançamento (conta a pagar) a partir de um item da fatura que não tem correspondência no sistema, com as mesmas opções da tela de revisão: rateio por categoria, recorrência (dia/tipo de dia/data fim), reembolso, pagadores adicionais e o que aprender do estabelecimento. Resolve nomes de pessoas e categorias para IDs automaticamente.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "faturaId": { "type": "string", "description": "ID da fatura (GUID)" },
            "conciliacaoId": { "type": "string", "description": "ID da sessão de conciliação (GUID)" },
            "itemId": { "type": "string", "description": "ID do item pendente (GUID)" },
            "descricao": { "type": "string", "description": "Descrição para o novo lançamento (ex: 'Mercado Livre - Eletrônicos')" },
            "aceitarLeituraParcial": { "type": "boolean", "description": "Aceite explícito da leitura parcial da fatura (soma dos itens diferente do total do documento), só depois de o usuário concordar — o mesmo botão \"Aceitar leitura parcial\" da tela. Sem ele, revisão com leitura parcial recusa o item. Padrão: false." },
            "formaPagamentoNome": { "type": "string", "description": "Nome da forma de pagamento. Padrão: 'Crédito'." },
        """ + LeitorOpcoesItemFatura.SchemaOpcoes + """
          },
          "required": ["faturaId", "conciliacaoId", "itemId", "descricao", "recebedorNome"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        var faturaId = args.IdObrigatorio("faturaId");
        var conciliacaoId = args.IdObrigatorio("conciliacaoId");
        var itemId = args.IdObrigatorio("itemId");
        var descricao = args.TextoObrigatorio("descricao", "descricao é obrigatória.");
        var recebedorNome = args.TextoObrigatorio("recebedorNome", "recebedorNome é obrigatório.");
        var formaPagamentoNome = args.Texto("formaPagamentoNome") ?? "Crédito";

        var item = await db.ItensConciliacao.AsNoTracking()
            .Where(i => i.Id == itemId && i.ConciliacaoId == conciliacaoId)
            .Select(i => new { i.Valor, i.StatusItem })
            .FirstOrDefaultAsync(cancellationToken);
        if (item is null)
            return RespostaFerramenta.NaoEncontrado("itemId", "Item de conciliação não encontrado.");

        // LOG-17: tudo o que impede a criação é conferido antes de cadastrar o recebedor novo, para não
        // deixar pessoa órfã quando o lançamento não pode ser criado.
        if (item.StatusItem != StatusItemConciliacao.Pendente)
            return ErroFerramenta.Criar(CodigoErroFerramenta.RegraNegocio, "Este item da fatura já foi processado.");
        var faturaAberta = await db.FaturasCartao.AsNoTracking()
            .AnyAsync(f => f.Id == faturaId && f.Status == StatusFaturaCartao.Aberta, cancellationToken);
        if (!faturaAberta)
            return ErroFerramenta.Criar(CodigoErroFerramenta.RegraNegocio, "A fatura não está aberta. Reabra a fatura antes de incluir lançamentos.");

        var vencimento = await db.FaturasCartao.AsNoTracking()
            .Where(f => f.Id == faturaId)
            .Select(f => (DateOnly?)f.DataVencimento)
            .FirstOrDefaultAsync(cancellationToken) ?? DataReferencia.Hoje(clock);
        var (lidas, erroOpcoes) = await new LeitorOpcoesItemFatura(referencias).LerAsync(
            System.Text.Json.Nodes.JsonNode.Parse(inputJson), item.Valor, vencimento, vencimento.Day, vencimento,
            descricao, permitirRecebedorNovo: true, cancellationToken);
        if (erroOpcoes is not null)
            return ErroFerramenta.Criar(CodigoErroFerramenta.Validacao, erroOpcoes);
        var opcoes = lidas!.Opcoes;
        if (opcoes.Rateios is null)
            return ErroFerramenta.Criar(CodigoErroFerramenta.Validacao,
                "Informe contaGerencialNome ou rateios para criar o lançamento do item.");

        var forma = await referencias.ResolverAsync(TipoReferencia.FormaPagamento, formaPagamentoNome, cancellationToken);
        if (Pendencia(forma, "formaPagamentoNome", formaPagamentoNome) is { } erroForma)
            return erroForma;

        var recebedor = await referencias.ResolverAsync(TipoReferencia.Pessoa, recebedorNome, cancellationToken);
        if (recebedor.Status is StatusResolucao.Ambigua or StatusResolucao.Inativa)
            return Pendencia(recebedor, "recebedorNome", recebedorNome)!;

        var (recebedorId, recebedorCadastrado) = recebedor.Item is { } existente
            ? (existente.Id, existente.Nome)
            : await CadastrarRecebedorAsync(recebedorNome, cancellationToken);

        var request = new CriarItemFaturaRequest(
            descricao,
            recebedorId,
            opcoes.PagadorId,
            forma.Item!.Id,
            opcoes.Rateios,
            opcoes.Recorrencia,
            opcoes.Reembolso,
            opcoes.Observacao,
            Aprender: opcoes.Aprender ?? true,
            CamposParaAprender: opcoes.CamposParaAprender,
            PagadoresAdicionaisIds: opcoes.PagadoresAdicionaisIds,
            ValoresPorPagador: opcoes.ValoresPorPagador,
            ModoDivisao: opcoes.ModoDivisao);

        if (args.Booleano("aceitarLeituraParcial") == true)
            await conciliacao.AceitarLeituraParcialAsync(faturaId, conciliacaoId, clock.UtcNow, cancellationToken);
        if (!await criarItem.CriarAsync(faturaId, conciliacaoId, itemId, request, cancellationToken))
            return RespostaFerramenta.NaoEncontrado("conciliacaoId", "Item ou sessão de conciliação não encontrados.");

        return RespostaFerramenta.Sucesso(
            "Lançamento criado e vinculado com sucesso. Preferências do estabelecimento foram salvas para próximas importações.",
            new
            {
                itemId,
                descricao,
                recebedor = recebedorCadastrado,
                recorrente = opcoes.Recorrencia is not null,
                reembolso = opcoes.Reembolso is not null
            });
    }

    /// <summary>Recebedor desconhecido vira pessoa AVULSA (nunca cadastrada), reaproveitada pelo nome.</summary>
    private async Task<(Guid Id, string Nome)> CadastrarRecebedorAsync(string nome, CancellationToken ct)
    {
        var avulsa = await avulsas.ObterOuCriarAsync(
            nome, comoPagador: false, comoRecebedor: true, Domain.Cadastros.Pessoas.TipoPessoa.Juridica,
            "Registrada pela conciliação via agente IA", ct);
        referencias.Invalidar(TipoReferencia.Pessoa);
        return (avulsa.Id, avulsa.Nome);
    }


    private static string? Pendencia(ResolucaoReferencia resolucao, string campo, string termo) => resolucao.Status switch
    {
        StatusResolucao.Resolvida => null,
        StatusResolucao.Inativa => ErroFerramenta.Criar(
            CodigoErroFerramenta.ReferenciaNaoEncontrada,
            $"O cadastro '{resolucao.Item?.Nome ?? termo}' está inativo e não pode ser usado em lançamentos.",
            campo: campo,
            opcoes: resolucao.Candidatos.Select(c => c.ComoOpcao()).ToList(),
            proximoPasso: "Pergunte ao usuário se quer reativar o cadastro ou usar uma opção ativa, e chame de novo com o nome correto."),
        StatusResolucao.Ambigua => ErroFerramenta.Criar(
            CodigoErroFerramenta.ReferenciaAmbigua,
            $"'{termo}' corresponde a mais de um cadastro. Pergunte ao usuário qual deles.",
            campo: campo,
            opcoes: resolucao.Candidatos.Select(c => c.ComoOpcao()).ToList(),
            proximoPasso: "Mostre as opções ao usuário e chame de novo com o nome exato."),
        _ => ErroFerramenta.Criar(
            CodigoErroFerramenta.ReferenciaNaoEncontrada,
            $"Nenhum cadastro chamado '{termo}'.",
            campo: campo,
            opcoes: resolucao.Candidatos.Select(c => c.ComoOpcao()).ToList(),
            proximoPasso: "Mostre as opções ao usuário (ou use carregar_contexto) e chame de novo com o nome correto.")
    };
}
