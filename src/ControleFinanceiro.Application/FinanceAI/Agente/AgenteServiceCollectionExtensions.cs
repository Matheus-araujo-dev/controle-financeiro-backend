using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

public static class AgenteServiceCollectionExtensions
{
    /// <summary>
    /// Pipeline do agente: resolução de nomes, erros estruturados, operações
    /// guiadas (com confirmação garantida por código) e ferramentas de contexto.
    /// Tudo scoped: o cache de referências vale só para a requisição.
    /// </summary>
    public static IServiceCollection AddAgenteFinanceiro(this IServiceCollection services)
    {
        services.AddScoped<IReferenciaResolver, ReferenciaResolver>();
        services.AddScoped<ResolvedorArgumentos>();
        services.AddScoped<ResolucaoCampos>();
        services.AddScoped<PlanejadorLancamento>();
        services.AddScoped<IExecutorFerramentas, ExecutorFerramentas>();
        services.AddScoped<IPapelAgente, PapelAgente>();
        services.AddScoped<IRegistroConfirmacoes, RegistroConfirmacoes>();
        services.AddScoped<IResumoCadastroPrompt, ResumoCadastroPrompt>();

        services.AddScoped<IFinanceTool, CarregarContextoTool>();
        services.AddScoped<IFinanceTool, DescreverOperacoesTool>();
        services.AddScoped<IFinanceTool, ConsultarManualTool>();
        AdicionarOperacaoComoFerramenta<CriarDespesaOperacao>(services);
        AdicionarOperacaoComoFerramenta<CriarReceitaOperacao>(services);
        AdicionarOperacaoComoFerramenta<LiquidarLancamentoOperacao>(services);
        AdicionarOperacaoComoFerramenta<CriarTransferenciaOperacao>(services);
        AdicionarOperacaoComoFerramenta<EditarTransferenciaOperacao>(services);
        AdicionarOperacaoComoFerramenta<CancelarTransferenciaOperacao>(services);
        AdicionarOperacaoComoFerramenta<AlterarLancamentoOperacao>(services);
        AdicionarOperacaoComoFerramenta<CancelarLancamentoOperacao>(services);
        AdicionarOperacaoComoFerramenta<EstornarLancamentoOperacao>(services);
        AdicionarOperacaoComoFerramenta<GerenciarFaturaOperacao>(services);
        AdicionarOperacaoComoFerramenta<DuplicarLancamentoOperacao>(services);
        AdicionarOperacaoComoFerramenta<CancelarReembolsoOperacao>(services);

        return services;
    }

    private static void AdicionarOperacaoComoFerramenta<TOperacao>(IServiceCollection services)
        where TOperacao : class, IOperacaoAgente
    {
        services.AddScoped<TOperacao>();
        services.AddScoped<IOperacaoAgente>(sp => sp.GetRequiredService<TOperacao>());
        services.AddScoped<IFinanceTool>(sp => new OperacaoTool(sp.GetRequiredService<TOperacao>(), sp.GetRequiredService<IClock>(), sp.GetRequiredService<IRegistroConfirmacoes>()));
    }
}
