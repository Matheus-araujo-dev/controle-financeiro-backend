using System.Reflection;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Tools;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.FinanceAI;

/// <summary>
/// Paridade tela x API x MCP: as ferramentas do MCP só formatam o resultado dos mesmos
/// AppServices/QueryServices dos controllers. Elas não podem montar consultas nem somas próprias
/// no <see cref="IAppDbContext"/>. A lista de exceções abaixo só pode diminuir: o teste também
/// falha quando uma ferramenta da lista deixa de usar o contexto e não foi removida dela.
/// </summary>
public sealed class FerramentasSemDbContextTests
{
    private static readonly HashSet<string> AindaNaoMigradas =
    [
        // TODO(PR-4): dashboard, resumo mensal, comparativo, relatório, fluxo e agenda passam a usar os
        // serviços de Dashboard (lote do resultado do mês).
        nameof(BuscarAgendaTool),
        nameof(BuscarDashboardTool),
        nameof(BuscarGastosPorCategoriaTool),
        nameof(BuscarGastosPorMembroTool),
        nameof(BuscarResumoMensalTool),
        nameof(CompararMesesTool),
        nameof(GerarRelatorioTool),
        nameof(ProjetarFluxoCaixaTool),
        nameof(BuscarFechamentosMensaisTool),
        // TODO(PR-5): saldo, investimentos, planos, metas de orçamento e contas bancárias por serviços de resumo.
        nameof(BuscarSaldoAtualTool),
        nameof(BuscarInvestimentosTool),
        nameof(BuscarPlanosTool),
        nameof(BuscarMetasOrcamentoTool),
        nameof(ListarCartoesTool),
        nameof(BuscarFaturasCartaoTool),
        // TODO(PR-7/PR-8): importação e conciliação de fatura de cartão.
        nameof(ImportarFaturaCartaoTool),
        nameof(IniciarConciliacaoFaturaTool),
        nameof(CriarItemConciliacaoTool),
        nameof(VincularItemConciliacaoTool),
        nameof(ListarItensPendentesConciliacaoTool),
        // TODO: cadastros e recorrências com leitura própria.
        nameof(BuscarFamiliaTool),
        nameof(ListarPessoasTool),
        nameof(ListarRecorrenciasTool),
        nameof(GerenciarCompraPlaneiadaTool),
        // Helpers internos de leitura (saldo por conta e itens de fatura) usados pelas ferramentas acima.
        "SaldoContasBancarias",
        "ItensFaturaAgente",
    ];

    private static IEnumerable<Type> Ferramentas() =>
        typeof(IFinanceTool).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsNested: false }
                && t.Namespace == typeof(IFinanceTool).Namespace
                && !t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false));

    // Construtor (injeção) ou parâmetro de método (helpers estáticos que recebem o contexto).
    private static bool DependeDoContexto(Type tipo)
    {
        const BindingFlags todos = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        return tipo.GetConstructors(todos).Cast<MethodBase>()
            .Concat(tipo.GetMethods(todos))
            .SelectMany(m => m.GetParameters())
            .Any(p => typeof(IAppDbContext).IsAssignableFrom(p.ParameterType));
    }

    [Fact]
    public void Ferramentas_nao_dependem_do_DbContext_fora_da_lista_de_excecoes()
    {
        var violacoes = Ferramentas()
            .Where(t => DependeDoContexto(t) && !AindaNaoMigradas.Contains(t.Name))
            .Select(t => t.Name)
            .OrderBy(n => n)
            .ToArray();

        violacoes.Should().BeEmpty(
            "ferramentas do MCP devem usar os mesmos AppServices/QueryServices da tela e da API, não o IAppDbContext");
    }

    [Fact]
    public void Lista_de_excecoes_so_diminui()
    {
        var porNome = Ferramentas().ToDictionary(t => t.Name);
        var sobrando = AindaNaoMigradas
            .Where(n => !porNome.TryGetValue(n, out var t) || !DependeDoContexto(t))
            .OrderBy(n => n)
            .ToArray();

        sobrando.Should().BeEmpty("ferramenta migrada (ou removida) deve sair da lista de exceções");
    }
}
