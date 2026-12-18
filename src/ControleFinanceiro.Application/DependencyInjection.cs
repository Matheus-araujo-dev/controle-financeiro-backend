using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using ControleFinanceiro.Application.Bootstrap;
using ControleFinanceiro.Application.Common.Cache;
using ControleFinanceiro.Application.Common.Validation;
using System.Reflection;

namespace ControleFinanceiro.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly));
        services.AddValidatorsFromAssemblyContaining<DomainValidator<object>>(ServiceLifetime.Transient);
        
        services.AddSingleton<IBootstrapCatalogService, BootstrapCatalogService>();
        services.AddSingleton<IValidationResultFactory, ValidationResultFactory>();
        services.AddScoped<ILookupCacheService, LookupCacheService>();
        services.AddScoped<Financeiro.Reembolsos.IReembolsoAppService, Financeiro.Reembolsos.ReembolsoAppService>();
        services.AddScoped<Financeiro.Reembolsos.IReembolsoRecorrenteService, Financeiro.Reembolsos.ReembolsoRecorrenteService>();
        services.AddScopedApplicationServices(typeof(DependencyInjection).Assembly);
        services.AddServicosDeApoio();
        return services;
    }

    /// <summary>
    /// Serviços internos fora da convenção de nomes, registrados um a um (ARQ-16): o tempo de vida
    /// fica explícito e nada entra no contêiner só por terminar em "Service".
    /// </summary>
    private static IServiceCollection AddServicosDeApoio(this IServiceCollection services)
    {
        services.AddSingleton<Conciliacao.ImportacaoFaturaExecutor>();
        services.AddSingleton<Conciliacao.SenhasImportacaoFatura>();
        services.AddMemoryCache();
        services.AddScoped<Dashboard.DashboardDbHelpers>();
        services.AddScoped<Financeiro.Investimentos.IndicadoresBcbService>();
        services.AddScoped<Financeiro.ContasPagar.ContaPagarSharedHelper>();
        services.AddScoped<Financeiro.Common.DuplicidadeContaService>();
        services.AddScoped<Financeiro.ContasReceber.ContaReceberSharedHelper>();
        services.AddScoped<Financeiro.Participantes.ParticipantesContaHelper>();
        services.AddScoped<Financeiro.Recorrencias.PreviaAlteracaoRecorrenciaService>();
        services.AddScoped<Financeiro.ContasPagar.CodigoPagamentoContaHelper>();
        services.AddScoped<Financeiro.CodigosPagamento.CodigoPagamentoExtracaoService>();
        services.AddScoped<ImportacoesWhatsapp.ImportacaoWhatsappSharedHelper>();
        services.AddScoped<Identidade.SessaoEmissor>();

        services.AddScopedComInterfaces<FinanceAI.AlertasEmailPushService>();
        services.AddScoped<Notificacoes.AlertasCalculador>();
        services.AddScopedComInterfaces<FinanceAI.AlertasVencimentoService>();
        services.AddScopedComInterfaces<FinanceAI.FinanceAgentService>();
        services.AddScopedComInterfaces<FinanceAI.FinanceCategorizacaoService>();
        services.AddScopedComInterfaces<FinanceAI.FinanceInsightsService>();
        services.AddScopedComInterfaces<FinanceAI.OrcamentoAgenteService>();
        services.AddScopedComInterfaces<FinanceAI.WhatsappMensagemService>();
        services.AddScopedComInterfaces<FinanceAI.WhatsappVinculoService>();
        services.AddScopedComInterfaces<FinanceAI.Agente.Operacoes.SugestaoLancamentoService>();
        services.AddScopedComInterfaces<Financeiro.Status.AtualizacaoStatusContasService>();
        services.AddScopedComInterfaces<Financeiro.Status.TransicaoStatusFuturoService>();
        services.AddScopedComInterfaces<Conciliacao.ConciliacaoBancariaSugestaoService>();
        services.AddScopedComInterfaces<Conciliacao.ConciliacaoSugestaoService>();
        services.AddScopedComInterfaces<Financeiro.ContasPagar.ContaPagarCriacaoService>();
        services.AddScopedComInterfaces<Financeiro.ContasPagar.ContaPagarLiquidacaoService>();
        services.AddScopedComInterfaces<Financeiro.ContasPagar.ContaPagarRecorrenciaService>();
        services.AddScoped<Financeiro.Common.ReclassificacaoCategoriaService>();
        services.AddScopedComInterfaces<Financeiro.ContasReceber.ContaReceberCriacaoService>();
        services.AddScopedComInterfaces<Financeiro.ContasReceber.ContaReceberLiquidacaoService>();
        services.AddScopedComInterfaces<Financeiro.ContasReceber.ContaReceberRecorrenciaService>();
        services.AddScopedComInterfaces<Cadastros.ContasGerenciais.ContasGerenciaisPadraoSeedService>();
        services.AddScopedComInterfaces<Cadastros.Pessoas.PessoaResumoFinanceiroService>();
        services.AddScopedComInterfaces<Dashboard.DashboardAnomaliasService>();
        services.AddScopedComInterfaces<Dashboard.DashboardCentralPrevisaoService>();
        services.AddScopedComInterfaces<Dashboard.DashboardComparativoMensalService>();
        services.AddScopedComInterfaces<Dashboard.DashboardContasGerenciaisService>();
        services.AddScopedComInterfaces<Dashboard.DashboardFluxoCaixaService>();
        services.AddScopedComInterfaces<Dashboard.DashboardResponsavelService>();
        services.AddScopedComInterfaces<Dashboard.DashboardResumoService>();
        services.AddScopedComInterfaces<ImportacoesWhatsapp.HeuristicMatchingService>();
        services.AddScopedComInterfaces<ImportacoesWhatsapp.HeuristicPredictionService>();
        services.AddScopedComInterfaces<ImportacoesWhatsapp.ImportacaoWhatsappAprovacaoService>();
        services.AddScopedComInterfaces<ImportacoesWhatsapp.ImportacaoWhatsappProcessamentoService>();
        services.AddScopedComInterfaces<ImportacoesWhatsapp.ImportacaoWhatsappRevisaoService>();
        // BootstrapCatalogService e LookupCacheService já são registrados acima;
        // InMemoryFeatureFlagService é Singleton (AddFeatureFlags).
        services.AddScoped<Common.Persistence.ExecucaoIdempotente>();
        // Usado pelo LimpezaSegurancaWorker; sem o registro a limpeza diária falhava ao resolver.
        services.AddScoped<Common.LimpezaPeriodicaService>();
        services.AddScoped<Common.Persistence.IOperacaoCorrente, Common.Persistence.OperacaoCorrente>();
        services.AddScoped<Common.Lote.ExecutorLote>();
        services.AddScoped<Common.Lixeira.ExclusaoLancamentoService>();
        return services;
    }

    private static void AddScopedComInterfaces<TServico>(this IServiceCollection services)
        where TServico : class
    {
        services.AddScoped<TServico>();
        foreach (var @interface in typeof(TServico).GetInterfaces().Where(i => i.IsPublic && i.Name.StartsWith('I')))
        {
            services.AddScoped(@interface, typeof(TServico));
        }
    }

    private static IServiceCollection AddScopedApplicationServices(
        this IServiceCollection services,
        Assembly assembly)
    {
        var applicationServiceTypes = assembly
            .GetTypes()
            .Where(type =>
                type is { IsClass: true, IsAbstract: false, IsPublic: true } &&
                (type.Name.EndsWith("AppService", StringComparison.Ordinal) ||
                 type.Name.EndsWith("CommandService", StringComparison.Ordinal) ||
                 type.Name.EndsWith("QueryService", StringComparison.Ordinal)))
            .OrderBy(type => type.FullName, StringComparer.Ordinal);

        foreach (var serviceType in applicationServiceTypes)
        {
            if (!serviceType.Name.EndsWith("AppService", StringComparison.Ordinal))
            {
                var interfaces = serviceType
                    .GetInterfaces()
                    .Where(@interface => @interface.IsPublic && @interface.Name.StartsWith('I'))
                    .ToArray();

                foreach (var @interface in interfaces)
                {
                    var interfaceRegistered = services.Any(descriptor =>
                        descriptor.ServiceType == @interface &&
                        descriptor.ImplementationType == serviceType);

                    if (!interfaceRegistered)
                    {
                        services.AddScoped(@interface, serviceType);
                    }
                }
            }

            var concreteRegistered = services.Any(descriptor =>
                descriptor.ServiceType == serviceType &&
                descriptor.ImplementationType == serviceType);

            if (!concreteRegistered)
            {
                services.AddScoped(serviceType);
            }
        }

        return services;
    }
}
