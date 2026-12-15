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
    PessoaAppService pessoas,
    IReferenciaResolver referencias,
    IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "criar_item_conciliacao";
    public string Description => "Cria um novo lançamento (conta a pagar) a partir de um item da fatura que não tem correspondência no sistema. Resolve nomes de pessoas e categorias para IDs automaticamente. Aprende preferências para futuras importações.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "faturaId": { "type": "string", "description": "ID da fatura (GUID)" },
            "conciliacaoId": { "type": "string", "description": "ID da sessão de conciliação (GUID)" },
            "itemId": { "type": "string", "description": "ID do item pendente (GUID)" },
            "descricao": { "type": "string", "description": "Descrição para o novo lançamento (ex: 'Mercado Livre - Eletrônicos')" },
            "recebedorNome": { "type": "string", "description": "Nome do recebedor/fornecedor. Se não existir, será criado." },
            "pagadorNome": { "type": "string", "description": "Nome do pagador da compra. Se omitido, fica sem pagador." },
            "contaGerencialNome": { "type": "string", "description": "Nome da categoria de despesa. Ex: 'Supermercado', 'Transporte'" },
            "formaPagamentoNome": { "type": "string", "description": "Nome da forma de pagamento. Padrão: 'Crédito'." },
            "ehRecorrente": { "type": "boolean", "description": "Se true, cria recorrência mensal. Padrão: false." },
            "observacao": { "type": "string", "description": "Observação opcional para o lançamento." }
          },
          "required": ["faturaId", "conciliacaoId", "itemId", "descricao", "recebedorNome", "contaGerencialNome"]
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
        var contaGerencialNome = args.TextoObrigatorio("contaGerencialNome", "contaGerencialNome é obrigatória.");
        var formaPagamentoNome = args.Texto("formaPagamentoNome") ?? "Crédito";
        var pagadorNome = args.Texto("pagadorNome");
        var ehRecorrente = args.Booleano("ehRecorrente") ?? false;

        var categoria = await referencias.ResolverAsync(TipoReferencia.CategoriaDespesa, contaGerencialNome, cancellationToken);
        if (Pendencia(categoria, "contaGerencialNome", contaGerencialNome) is { } erroCategoria)
            return erroCategoria;

        var forma = await referencias.ResolverAsync(TipoReferencia.FormaPagamento, formaPagamentoNome, cancellationToken);
        if (Pendencia(forma, "formaPagamentoNome", formaPagamentoNome) is { } erroForma)
            return erroForma;

        Guid? pagadorId = null;
        if (pagadorNome is not null)
        {
            var pagador = await referencias.ResolverAsync(TipoReferencia.Pessoa, pagadorNome, cancellationToken);
            if (Pendencia(pagador, "pagadorNome", pagadorNome) is { } erroPagador)
                return erroPagador;
            pagadorId = pagador.Item!.Id;
        }

        var recebedor = await referencias.ResolverAsync(TipoReferencia.Pessoa, recebedorNome, cancellationToken);
        if (recebedor.Status is StatusResolucao.Ambigua or StatusResolucao.Inativa)
            return Pendencia(recebedor, "recebedorNome", recebedorNome)!;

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

        var (recebedorId, recebedorCadastrado) = recebedor.Item is { } existente
            ? (existente.Id, existente.Nome)
            : await CadastrarRecebedorAsync(recebedorNome, cancellationToken);

        var request = new CriarItemFaturaRequest(
            descricao,
            recebedorId,
            pagadorId,
            forma.Item!.Id,
            [new RateioRequest(categoria.Item!.Id, item.Valor)],
            ehRecorrente ? await RecorrenciaMensalAsync(faturaId, cancellationToken) : null,
            null,
            args.Texto("observacao"));

        if (!await criarItem.CriarAsync(faturaId, conciliacaoId, itemId, request, cancellationToken))
            return RespostaFerramenta.NaoEncontrado("conciliacaoId", "Item ou sessão de conciliação não encontrados.");

        return RespostaFerramenta.Sucesso(
            "Lançamento criado e vinculado com sucesso. Preferências do estabelecimento foram salvas para próximas importações.",
            new
            {
                itemId,
                descricao,
                recebedor = recebedorCadastrado,
                categoria = categoria.Item.Nome,
                recorrente = ehRecorrente
            });
    }

    private async Task<(Guid Id, string Nome)> CadastrarRecebedorAsync(string nome, CancellationToken ct)
    {
        var pessoa = await pessoas.CriarAsync(
            new CriarPessoaRequest(
                nome,
                PessoaTipo.Juridica,
                null,
                null,
                null,
                "Criado automaticamente pela conciliação via agente IA",
                [],
                EhPagador: false,
                EhRecebedor: true),
            ct);
        referencias.Invalidar(TipoReferencia.Pessoa);
        return (pessoa.Id, pessoa.Nome);
    }

    private async Task<RecorrenciaConfigRequest?> RecorrenciaMensalAsync(Guid faturaId, CancellationToken ct)
    {
        var vencimento = await db.FaturasCartao.AsNoTracking()
            .Where(f => f.Id == faturaId)
            .Select(f => (DateOnly?)f.DataVencimento)
            .FirstOrDefaultAsync(ct);

        return vencimento is { } data
            ? new RecorrenciaConfigRequest(TipoPeriodicidadeRecorrencia.Mensal, TipoDiaRecorrencia.DiaFixo, data.Day, data, null, false, null)
            : null;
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
