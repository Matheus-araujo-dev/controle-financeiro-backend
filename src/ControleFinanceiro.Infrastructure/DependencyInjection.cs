using ControleFinanceiro.Application.Cadastros.ContasGerenciais;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Alertas;
using ControleFinanceiro.Application.Dashboard;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Application.Identidade;
using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Anexos;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Infrastructure.Alertas;
using ControleFinanceiro.Infrastructure.Armazenamento;
using ControleFinanceiro.Infrastructure.FinanceAI;
using ControleFinanceiro.Infrastructure.ImportacoesWhatsapp;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.Infrastructure.Persistence.Repositories;
using ControleFinanceiro.Infrastructure.Identity;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Nome de aplicação do Data Protection, igual em todas as instâncias e deploys.</summary>
    public const string NomeAplicacaoDataProtection = "ControleFinanceiro";

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = ResolveConnectionString(
            configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' was not configured."));

        var redisConnectionString = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConnectionString))
        {
            services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = redisConnectionString;
                options.InstanceName = "CF:";
            });
        }
        else
        {
            services.AddDistributedMemoryCache();
        }

        services.AddHttpContextAccessor();
        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.Configure<IdentidadeOptions>(configuration.GetSection(IdentidadeOptions.SectionName));
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddScoped<IGoogleTokenValidator, GoogleTokenValidator>();
        services.AddMemoryCache();
        services.AddSingleton<IRegistroUsoUnico, RegistroUsoUnicoMemoria>();

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsqlOptions =>
                {
                    npgsqlOptions.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
                    npgsqlOptions.EnableRetryOnFailure(
                        maxRetryCount: 5,
                        maxRetryDelay: TimeSpan.FromSeconds(30),
                        errorCodesToAdd: null);
                    npgsqlOptions.CommandTimeout(30);
                }));
        services.AddScoped<IAppDbContext>(serviceProvider => serviceProvider.GetRequiredService<AppDbContext>());
        services.AddScoped<IAtomicOperation, AtomicOperation>();
        services.AddScoped<ISimulacaoEscrita, SimulacaoEscrita>();
        services.AddScoped<IPontoDeSalvamento, PontoDeSalvamento>();
        services.AddScoped<IDesfazerOperacao, DesfazerOperacaoService>();
        services.AddScoped<ControleFinanceiro.Application.Privacidade.IDadosFamilia, Privacidade.DadosFamilia>();
        services.AddScoped<ControleFinanceiro.Application.Privacidade.IAuditoriaPrivacidade, Privacidade.AuditoriaPrivacidade>();
        services.AddScoped<IContaPagarRepository, ContaPagarRepository>();
        services.AddScoped<IContaReceberRepository, ContaReceberRepository>();
        services.AddScoped<IPessoaRepository, PessoaRepository>();
        services.AddScoped<IMesclagemPessoas, Persistence.Pessoas.MesclagemPessoas>();
        services.AddScoped<IContaGerencialRepository, ContaGerencialRepository>();
        services.AddScoped<IStatusDbContext>(serviceProvider => serviceProvider.GetRequiredService<AppDbContext>());
        services.AddScoped<ICadastrosDbContext>(serviceProvider => serviceProvider.GetRequiredService<AppDbContext>());
        AdicionarArmazenamentoDeArquivos(services, configuration);
        services.AddScoped<AnexoAppService>();
    services.AddScoped<ControleFinanceiro.Application.Identidade.ApiKeyAppService>();
        services.AddScoped<ConciliacaoAppService>();
        services.AddScoped<ControleFinanceiro.Application.Cadastros.Pessoas.PessoaResumoFinanceiroService>();
        services.AddScoped<IDocumentExtractor, DefaultDocumentExtractor>();
        services.AddScoped<ControleFinanceiro.Application.Financeiro.Importacao.IPdfFaturaReader, BradescoPdfFaturaReader>();
        services.Configure<InvoiceOcrOptions>(configuration.GetSection("InvoiceOcr"));
        services.AddScoped<IInvoiceImageOcr, TesseractImageOcr>();
        services.AddScoped<IInvoicePdfTextReader, PythonPdfTextReader>();
        services.AddScoped<IImportSuggestionService, HeuristicImportSuggestionService>();

        // Agente IA — ferramentas (cada IFinanceTool é resolvida por IEnumerable<IFinanceTool>)
        services.AddAgenteFinanceiro();
        services.AddScoped<IFinanceTool, ListarCategoriasTool>();
        services.AddScoped<IFinanceTool, BuscarSaldoAtualTool>();
        services.AddScoped<IFinanceTool, BuscarResumoMensalTool>();
        services.AddScoped<IFinanceTool, BuscarGastosPorCategoriaTool>();
        services.AddScoped<IFinanceTool, BuscarGastosPorMembroTool>();
        services.AddScoped<IFinanceTool, ListarPessoasTool>();
        services.AddScoped<IFinanceTool, BuscarContasAPagarTool>();
        services.AddScoped<IFinanceTool, BuscarContasAReceberTool>();
        services.AddScoped<IFinanceTool, BuscarFaturasCartaoTool>();
        services.AddScoped<IFinanceTool, BuscarMovimentacoesTool>();
        services.AddScoped<IFinanceTool, ListarRecorrenciasTool>();
        services.AddScoped<IFinanceTool, CompararMesesTool>();
        services.AddScoped<IFinanceTool, GerarRelatorioTool>();
        services.AddScoped<IFinanceTool, BuscarTransferenciasTool>();
        services.AddScoped<IFinanceTool, BuscarHistoricoTool>();
        services.AddScoped<IFinanceTool, BuscarAuditoriaTool>();
        services.AddScoped<IFinanceTool, BuscarInvestimentosTool>();
        services.AddScoped<IFinanceTool, BuscarPlanosTool>();
        services.AddScoped<IFinanceTool, BuscarMetasOrcamentoTool>();
        services.AddScoped<IFinanceTool, BuscarFechamentosMensaisTool>();
        services.AddScoped<IFinanceTool, ProjetarFluxoCaixaTool>();
        services.AddScoped<IFinanceTool, GerenciarRecorrenciaTool>();
        services.AddScoped<IFinanceTool, GerenciarInvestimentoTool>();
        services.AddScoped<IFinanceTool, GerenciarPlanoTool>();
        services.AddScoped<IFinanceTool, GerenciarMetaOrcamentoTool>();
        services.AddScoped<IFinanceTool, ImportarFaturaCartaoTool>();
        services.AddScoped<IFinanceTool, ConfirmarImportacaoFaturaCartaoTool>();
        services.AddScoped<IFinanceTool, ListarCartoesTool>();
        services.AddScoped<IFinanceTool, ListarContasBancariasTool>();
        services.AddScoped<IFinanceTool, GerenciarCartaoTool>();
        services.AddScoped<IFinanceTool, GerenciarContaBancariaTool>();
        services.AddScoped<IFinanceTool, GerenciarPessoaTool>();
        services.AddScoped<IFinanceTool, ExcluirLancamentoTool>();
        services.AddScoped<IFinanceTool, ListarLixeiraTool>();
        services.AddScoped<IFinanceTool, RestaurarDaLixeiraTool>();
        services.AddScoped<IFinanceTool, DesfazerOperacaoTool>();
        services.AddScoped<IFinanceTool, GerenciarCategoriaTool>();
        services.AddScoped<IFinanceTool, GerenciarFormaPagamentoTool>();
        services.AddScoped<IFinanceTool, GerenciarFechamentoTool>();
        services.AddScoped<IFinanceTool, GerenciarCompraPlaneiadaTool>();
        services.AddScoped<IFinanceTool, BuscarDashboardTool>();
        services.AddScoped<IFinanceTool, IniciarConciliacaoFaturaTool>();
        services.AddScoped<IFinanceTool, ListarItensPendentesConciliacaoTool>();
        services.AddScoped<IFinanceTool, VincularItemConciliacaoTool>();
        services.AddScoped<IFinanceTool, CriarItemConciliacaoTool>();
        services.AddScoped<IFinanceTool, IgnorarItemConciliacaoTool>();
        services.AddScoped<IFinanceTool, ProcessarRevisaoFaturaTool>();
        services.AddScoped<IFinanceTool, PreviaReembolsoItemFaturaTool>();
        services.AddScoped<IFinanceTool, CriarReembolsoTool>();
        services.AddScoped<IFinanceTool, CriarReembolsoContaReceberTool>();
        services.AddScoped<IFinanceTool, GerenciarReembolsoRecorrenteTool>();
        services.AddScoped<IFinanceTool, IniciarConciliacaoBancariaTool>();
        services.AddScoped<IFinanceTool, BuscarConciliacoesBancariasTool>();
        services.AddScoped<IFinanceTool, GerenciarItemConciliacaoBancariaTool>();
        services.AddScoped<IFinanceTool, ListarCandidatosConciliacaoBancariaTool>();
        services.AddScoped<IFinanceTool, ExtrairCodigosPagamentoTool>();
        services.AddScoped<IFinanceTool, BuscarImportacoesWhatsappTool>();
        services.AddScoped<IFinanceTool, GerenciarImportacaoWhatsappTool>();
        services.AddScoped<IFinanceTool, GerenciarItemImportacaoWhatsappTool>();
        services.AddScoped<IFinanceTool, BuscarAnexosTool>();
        services.AddScoped<IFinanceTool, GerenciarAnexosTool>();
        services.AddScoped<IFinanceTool, BuscarDetalheTool>();
        services.AddScoped<IFinanceTool, BuscarAgendaTool>();
        services.AddScoped<IFinanceTool, SimularCompraTool>();
        services.AddScoped<IFinanceTool, BuscarFamiliaTool>();
        services.AddScoped<IFinanceTool, BuscarAlertasTool>();
        services.AddScoped<IFinanceTool, DispensarAlertaTool>();
        services.AddScoped<IFinanceTool, BuscarConfiguracaoAlertasTool>();
        services.AddScoped<IFinanceTool, AtualizarConfiguracaoAlertasTool>();
        services.AddScoped<IFinanceTool, GerarGraficoTool>();
        services.AddScoped<IFinanceTool, GerarExcelTool>();
        services.AddScoped<IFinanceTool, GerarPdfTool>();
        services.AddScoped<IFinanceTool, GerarApresentacaoTool>();
        services.AddScoped<IFinanceTool, LerDocumentoAnexoTool>();
        services.AddScoped<IRetencaoAuditoria, RetencaoAuditoria>();
        services.AddScoped<IContentGenerator, ContentGenerationService>();
        services.AddScoped<IDocumentReaderService, DocumentReaderService>();
        services.AddScoped<IFinanceAgentService, FinanceAgentService>();
        services.Configure<OrcamentoAgenteOptions>(configuration.GetSection(OrcamentoAgenteOptions.SectionName));
        services.AddScoped<FinanceInsightsService>();
        services.AddScoped<FinanceCategorizacaoService>();
        services.AddScoped<IWhatsappMensagemService, WhatsappMensagemService>();
        services.AddScoped<IWhatsappVinculoService, WhatsappVinculoService>();
        services.AddScoped<IExtracaoImagemFinanceiroService, ClaudeVisionExtracaoService>();
        services.AddScoped<AlertasVencimentoService>();

        services.Configure<WhatsappBridgeOptions>(configuration.GetSection(WhatsappBridgeOptions.SectionName));
        services.Configure<AlertasWhatsappOptions>(configuration.GetSection(AlertasWhatsappOptions.SectionName));
        services.Configure<ControleFinanceiro.Application.Notificacoes.AlertasConfiguraveisOptions>(
            configuration.GetSection(ControleFinanceiro.Application.Notificacoes.AlertasConfiguraveisOptions.SectionName));

        // Alertas email/push
        services.Configure<ResendOptions>(configuration.GetSection(ResendOptions.SectionName));
        services.Configure<VapidOptions>(configuration.GetSection(VapidOptions.SectionName));
        services.AddScoped<AlertasEmailPushService>();

        // Endereço e chave do Resend vão em cada requisição (ResendEmailService).
        services.AddHttpClient<ResendEmailService>(client => client.Timeout = TimeSpan.FromSeconds(20));
        // LOG-25: indicadores do BCB por cliente tipado, fora da camada Application.
        services.AddHttpClient<ControleFinanceiro.Application.Financeiro.Investimentos.IIndicadoresBcbClient, Investimentos.BcbIndicadoresClient>(client =>
        {
            client.BaseAddress = new Uri(Investimentos.BcbIndicadoresClient.BaseAddress);
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        // Resolve pelo cliente tipado: registrar a classe direto injetava um HttpClient sem BaseAddress.
        services.AddScoped<IEmailAlertaService>(sp => sp.GetRequiredService<ResendEmailService>());

        // O endpoint de push é informado pelo usuário: só conecta em endereço público.
        services.AddHttpClient<WebPushService>()
            .ConfigurePrimaryHttpMessageHandler(ConexaoDestinoPublico.CriarHandler);
        // Resolve pelo cliente tipado: registrar a classe direto injetava um HttpClient sem BaseAddress.
        services.AddScoped<IPushAlertaService>(sp => sp.GetRequiredService<WebPushService>());

        services.AddHostedService<AlertasEmailPushHostedService>();
        services.Configure<LlmOptions>(configuration.GetSection(LlmOptions.SectionName));
        services.Configure<OpenAiOptions>(configuration.GetSection(OpenAiOptions.SectionName));

        // Registro único de políticas de resiliência (retry + circuit breaker compartilhado por cliente).
        services.AddPolicyRegistry((sp, registry) =>
        {
            var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
            foreach (var client in new[] { "Anthropic", "OpenAiCompatible", "Whisper", "WhatsappBridge" })
            {
                var logger = loggerFactory.CreateLogger($"HttpResilience.{client}");
                // LLM e transcrição são POST cobrados: retry restrito (PERF-08). A bridge mantém o retry de transitórios.
                registry.Add($"{client}.retry", client == "WhatsappBridge"
                    ? HttpResiliencePolicies.RetryPolicy(logger, client)
                    : HttpResiliencePolicies.RetryPolicyLlm(logger, client));
                registry.Add($"{client}.cb", HttpResiliencePolicies.CircuitBreakerPolicy(logger, client));
            }
        });


        // LLM — resolução por requisição (não em startup): a configuração do
        // banco (por família) prevalece sobre o appsettings, então trocar o
        // provedor na UI não exige restart. Ver ResolvingLlmClient.
        // Chaves no banco: no disco do container elas sumiam a cada deploy e a chave de LLM
        // gravada pela família ficava ilegível (LOG-03). Nome fixo para todas as instâncias.
        services.AddDataProtection()
            .SetApplicationName(NomeAplicacaoDataProtection)
            .PersistKeysToDbContext<AppDbContext>();
        // Cada provedor tem o seu circuit breaker: falha de um não abre o do outro (SEG-38). O tempo
        // máximo por chamada (60 s) é definido no ResolvingLlmClient, ao montar o cliente.
        services.AddHttpClient("Anthropic")
            .AddPolicyHandlerFromRegistry("Anthropic.retry")
            .AddPolicyHandlerFromRegistry("Anthropic.cb");
        services.AddHttpClient("OpenAiCompatible")
            .AddPolicyHandlerFromRegistry("OpenAiCompatible.retry")
            .AddPolicyHandlerFromRegistry("OpenAiCompatible.cb");
        // BaseUrl definida pela família: sem o circuit breaker compartilhado (uma
        // URL ruim de uma família não pode derrubar o provedor das outras) e só
        // conecta em endereço público.
        services.AddHttpClient(ResolvingLlmClient.ClienteBaseUrlDaFamilia)
            .ConfigurePrimaryHttpMessageHandler(ConexaoDestinoPublico.CriarHandler)
            .AddPolicyHandlerFromRegistry("OpenAiCompatible.retry");
        services.AddScoped<ILlmEffectiveOptionsResolver, LlmEffectiveOptionsResolver>();
        services.AddScoped<ILlmApiKeyProtector, LlmApiKeyProtector>();
        services.AddScoped<MuseLlmClient>();
        services.AddScoped<ResolvingLlmClient>();
        // Toda chamada ao provedor passa pelo orçamento diário da família (SEG-08).
        services.AddScoped(sp => new LlmComOrcamento(
            sp.GetRequiredService<ResolvingLlmClient>(),
            sp.GetRequiredService<ResolvingLlmClient>(),
            sp.GetRequiredService<IOrcamentoAgenteService>(),
            sp.GetRequiredService<IAppDbContext>()));
        services.AddScoped<ILlmClient>(sp => sp.GetRequiredService<LlmComOrcamento>());
        services.AddScoped<ILlmVisionClient>(sp => sp.GetRequiredService<LlmComOrcamento>());

        var openAiOptions = configuration.GetSection(OpenAiOptions.SectionName).Get<OpenAiOptions>() ?? new OpenAiOptions();
        if (!string.IsNullOrWhiteSpace(openAiOptions.ApiKey))
        {
            services.AddHttpClient<WhisperTranscricaoService>(client =>
            {
                client.BaseAddress = new Uri("https://api.openai.com/v1/");
                client.DefaultRequestHeaders.Add("Authorization", $"Bearer {openAiOptions.ApiKey}");
                client.Timeout = TimeSpan.FromSeconds(120);
            })
                .AddPolicyHandlerFromRegistry("Whisper.retry")
                .AddPolicyHandlerFromRegistry("Whisper.cb");
            services.AddScoped<ITranscricaoAudioService, WhisperTranscricaoService>();
        }
        else
        {
            services.AddScoped<ITranscricaoAudioService, FakeTranscricaoService>();
        }

        // Outbound WhatsApp — chama o bridge Node.js para mensagens proativas
        var bridgeOptions = configuration.GetSection(WhatsappBridgeOptions.SectionName).Get<WhatsappBridgeOptions>() ?? new WhatsappBridgeOptions();
        services.AddHttpClient<WhatsappOutboundService>(client =>
        {
            client.BaseAddress = new Uri(bridgeOptions.OutboundUrl.TrimEnd('/') + "/");
            if (!string.IsNullOrWhiteSpace(bridgeOptions.ApiKey))
                client.DefaultRequestHeaders.Add("X-Internal-ApiKey", bridgeOptions.ApiKey);
            client.Timeout = TimeSpan.FromSeconds(15);
        })
            .AddPolicyHandlerFromRegistry("WhatsappBridge.retry")
            .AddPolicyHandlerFromRegistry("WhatsappBridge.cb");
        services.AddScoped<IWhatsappOutboundService>(sp => sp.GetRequiredService<WhatsappOutboundService>());
        services.AddHostedService<AlertasWhatsappHostedService>();

        return services;
    }

    /// <summary>
    /// ARQ-02: o disco do container é apagado a cada deploy, então anexos, arquivos de importação e
    /// arquivos gerados pelo agente ficam no PostgreSQL por padrão. <c>Armazenamento:Provedor = Local</c>
    /// usa <c>App_Data</c> no disco, só para desenvolvimento.
    /// </summary>
    internal static void AdicionarArmazenamentoDeArquivos(IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(ArmazenamentoOptions.SectionName).Get<ArmazenamentoOptions>() ?? new ArmazenamentoOptions();
        if (options.UsaDiscoLocal)
        {
            services.AddScoped<IFileStorage, LocalImportFileStorage>();
            services.AddScoped<IAnexoFileStorage, Anexos.LocalAnexoFileStorage>();
            services.AddScoped<IAgentFileService, LocalAgentFileService>();
            return;
        }

        services.AddScoped<ArquivosBanco>();
        services.AddScoped<IFileStorage, BancoImportFileStorage>();
        services.AddScoped<ControleFinanceiro.Application.Financeiro.Importacao.IArquivoImportacaoFaturaStorage, BancoImportacaoFaturaStorage>();
        services.AddScoped<IAnexoFileStorage, BancoAnexoFileStorage>();
        services.AddScoped<IAgentFileService, BancoAgentFileService>();
    }

    // Railway injects DATABASE_URL as a postgres:// URI; Npgsql expects key=value format.
    // SEG-38: porta ausente vira 5432 (não -1), usuário e senha são decodificados, o resultado sai do
    // builder do Npgsql (uma senha com ';' não injeta parâmetros) e o "sslmode" da URL é respeitado —
    // ex.: ?sslmode=verify-full para validar o certificado. Sem ele, SSL obrigatório (Require).
    internal static string ResolveConnectionString(string cs)
    {
        if (!cs.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !cs.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return cs;

        var uri = new Uri(cs);
        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
            SslMode = LerSslMode(uri.Query)
        };

        return builder.ConnectionString;
    }

    private static Npgsql.SslMode LerSslMode(string query)
    {
        foreach (var parte in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var chaveValor = parte.Split('=', 2);
            if (chaveValor.Length == 2
                && chaveValor[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase)
                && Enum.TryParse<Npgsql.SslMode>(chaveValor[1].Replace("-", string.Empty), ignoreCase: true, out var modo))
            {
                return modo;
            }
        }

        return Npgsql.SslMode.Require;
    }
}
