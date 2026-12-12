using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Events;
using SharedKernelEvent = ControleFinanceiro.SharedKernel.Common.IDomainEvent;
using ControleFinanceiro.Domain.Cadastros.ContasBancarias;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Cadastros.FormasPagamento;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Anexos;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using ControleFinanceiro.Domain.PlanejamentoCompras;
using ControleFinanceiro.SharedKernel.Abstractions;
using ControleFinanceiro.SharedKernel.Common;
using ControleFinanceiro.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Infrastructure.Persistence;

public sealed class AppDbContext(
    DbContextOptions<AppDbContext> options,
    IClock? clock = null,
    ICurrentUser? currentUser = null,
    IDomainEventDispatcher? eventDispatcher = null) : DbContext(options), IAppDbContext
{
    private readonly IClock _clock = clock ?? new DefaultClock();
    private readonly ICurrentUser _currentUser = currentUser ?? new AnonymousCurrentUser();
    private Guid? _workspaceCorrente = currentUser?.WorkspaceId ?? currentUser?.FamiliaId;

    public Guid? WorkspaceCorrente => _workspaceCorrente;

    public Guid? FamiliaCorrente => WorkspaceCorrente;

    public void DefinirWorkspaceCorrente(Guid workspaceId)
    {
        if (workspaceId == Guid.Empty)
        {
            throw new ArgumentException("Workspace e obrigatorio.", nameof(workspaceId));
        }

        _workspaceCorrente = workspaceId;
    }

    public void DefinirFamiliaCorrente(Guid familiaId) => DefinirWorkspaceCorrente(familiaId);

    public void LimparChangeTracker() => ChangeTracker.Clear();

    public DbSet<MemoriaEstabelecimento> MemoriasEstabelecimento => Set<MemoriaEstabelecimento>();

    public DbSet<AuditTrailEntry> AuditTrailEntries => Set<AuditTrailEntry>();

    public async Task<IReadOnlyList<AuditEntryDto>> GetAuditEntriesAsync(
        string entityName,
        Guid entityId,
        CancellationToken cancellationToken)
    {
        return await AuditTrailEntries
            .AsNoTracking()
            .Where(e => e.EntityName == entityName && e.EntityId == entityId)
            .OrderBy(e => e.OccurredAtUtc)
            .Select(e => new AuditEntryDto(e.Id, e.EntityName, e.EntityId, e.Action, e.ExecutedBy, e.OccurredAtUtc, e.BeforeJson, e.AfterJson))
            .ToListAsync(cancellationToken);
    }

    public DbSet<Pessoa> Pessoas => Set<Pessoa>();

    public DbSet<PessoaChavePix> PessoasChavesPix => Set<PessoaChavePix>();

    public DbSet<FormaPagamento> FormasPagamento => Set<FormaPagamento>();

    public DbSet<ContaBancaria> ContasBancarias => Set<ContaBancaria>();

    public DbSet<Cartao> Cartoes => Set<Cartao>();

    public DbSet<ContaGerencial> ContasGerenciais => Set<ContaGerencial>();

    public DbSet<StatusConta> StatusContas => Set<StatusConta>();

    public DbSet<StatusMovimentacao> StatusMovimentacoes => Set<StatusMovimentacao>();

    public DbSet<ContaPagar> ContasPagar => Set<ContaPagar>();

    public DbSet<ContaReceber> ContasReceber => Set<ContaReceber>();

    public DbSet<RateioContaGerencial> RateiosContaGerencial => Set<RateioContaGerencial>();

    public DbSet<MetaOrcamento> MetasOrcamento => Set<MetaOrcamento>();

    public DbSet<MovimentacaoFinanceira> MovimentacoesFinanceiras => Set<MovimentacaoFinanceira>();

    public DbSet<FaturaCartao> FaturasCartao => Set<FaturaCartao>();

    public DbSet<RegraRecorrencia> RegrasRecorrencia => Set<RegraRecorrencia>();

    public DbSet<Transferencia> Transferencias => Set<Transferencia>();

    public DbSet<Plano> Planos => Set<Plano>();

    public DbSet<Investimento> Investimentos => Set<Investimento>();

    public DbSet<FechamentoMensal> FechamentosMensais => Set<FechamentoMensal>();

    public DbSet<ImportacaoWhatsapp> ImportacoesWhatsapp => Set<ImportacaoWhatsapp>();

    public DbSet<ItemImportadoWhatsapp> ItensImportadosWhatsapp => Set<ItemImportadoWhatsapp>();

    public DbSet<PlanejamentoCompra> ComprasPlanejadas => Set<PlanejamentoCompra>();

    public DbSet<AiConversa> AiConversas => Set<AiConversa>();

    public DbSet<AiMensagem> AiMensagens => Set<AiMensagem>();

    public DbSet<AiToolCall> AiToolCalls => Set<AiToolCall>();

    public DbSet<WhatsappUsuario> WhatsappUsuarios => Set<WhatsappUsuario>();

    public DbSet<WhatsappConfigAlerta> WhatsappConfigAlertas => Set<WhatsappConfigAlerta>();

    public DbSet<AlertaWhatsappEnviado> AlertasWhatsappEnviados => Set<AlertaWhatsappEnviado>();

    public DbSet<ConfiguracaoNotificacao> ConfiguracoesNotificacao => Set<ConfiguracaoNotificacao>();

    public DbSet<ConfiguracaoLlm> ConfiguracoesLlm => Set<ConfiguracaoLlm>();

    public DbSet<MuseLlmSolicitacao> MuseLlmSolicitacoes => Set<MuseLlmSolicitacao>();

    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();

    public DbSet<AlertaDigitalEnviado> AlertasDigitaisEnviados => Set<AlertaDigitalEnviado>();

    public DbSet<Anexo> Anexos => Set<Anexo>();

    public DbSet<AnexoVinculo> AnexoVinculos => Set<AnexoVinculo>();

    public DbSet<Domain.Conciliacao.Conciliacao> Conciliacoes => Set<Domain.Conciliacao.Conciliacao>();

    public DbSet<ItemConciliacao> ItensConciliacao => Set<ItemConciliacao>();

    public DbSet<Usuario> Usuarios => Set<Usuario>();

    public DbSet<Familia> Familias => Set<Familia>();

    public DbSet<MembroFamilia> MembrosFamilia => Set<MembroFamilia>();

    public DbSet<ConviteFamilia> ConvitesFamilia => Set<ConviteFamilia>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public override int SaveChanges()
    {
        SincronizarFaturasCartaoAsync(CancellationToken.None).GetAwaiter().GetResult();
        PrepareAuditableEntities();
        RenovarConcurrencyStamps();
        return base.SaveChanges();
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await SincronizarFaturasCartaoAsync(cancellationToken);
        PrepareAuditableEntities();
        RenovarConcurrencyStamps();

        var events = ChangeTracker.Entries<Entity>()
            .SelectMany(e => e.Entity.DomainEvents)
            .ToList();

        foreach (var entry in ChangeTracker.Entries<Entity>())
        {
            entry.Entity.ClearDomainEvents();
        }

        var result = await base.SaveChangesAsync(cancellationToken);

        if (eventDispatcher is not null && events.Count > 0)
        {
            await eventDispatcher.DispatchAsync((IEnumerable<SharedKernelEvent>)events, cancellationToken);
        }

        return result;
    }

    private static readonly HashSet<string> PropriedadesDeItemDeFatura =
    [
        nameof(ContaPagar.CartaoId),
        nameof(ContaPagar.DataVencimento),
        nameof(ContaPagar.ValorLiquido),
        nameof(ContaPagar.StatusContaId)
    ];

    private bool _sincronizandoFaturas;

    /// <summary>
    /// PERF-01/INT-15: antes de gravar, recalcula as faturas das competências tocadas por compras de
    /// cartão incluídas, alteradas ou excluídas nesta unidade de trabalho (e de todo o cartão quando
    /// os dias de fechamento/vencimento mudam). Assim toda escrita — tela, importação, conciliação,
    /// agente ou worker — mantém a fatura coerente, e as leituras não precisam sincronizar.
    /// </summary>
    private async Task SincronizarFaturasCartaoAsync(CancellationToken cancellationToken)
    {
        if (_sincronizandoFaturas || !_workspaceCorrente.HasValue || _workspaceCorrente == Guid.Empty)
        {
            return;
        }

        var workspace = _workspaceCorrente.Value;
        var compras = new List<CompraCartaoAlterada>();
        foreach (var entry in ChangeTracker.Entries<ContaPagar>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted) ||
                (entry.Entity.FamiliaId != Guid.Empty && entry.Entity.FamiliaId != workspace))
            {
                continue;
            }

            var cartaoAnterior = entry.State == EntityState.Added ? null : entry.Property(x => x.CartaoId).OriginalValue;
            if (!entry.Entity.CartaoId.HasValue && !cartaoAnterior.HasValue)
            {
                continue;
            }

            if (entry.State == EntityState.Modified &&
                !entry.Properties.Any(p => p.IsModified && PropriedadesDeItemDeFatura.Contains(p.Metadata.Name)))
            {
                continue;
            }

            compras.Add(new CompraCartaoAlterada(
                entry.Entity.Id,
                entry.Entity.CartaoId,
                entry.Entity.StatusContaId,
                entry.Entity.DataVencimento,
                entry.Entity.ValorLiquido,
                entry.State == EntityState.Deleted,
                cartaoAnterior,
                entry.State == EntityState.Added ? null : entry.Property(x => x.DataVencimento).OriginalValue));
        }

        var cartoesCompletos = ChangeTracker.Entries<Cartao>()
            .Where(e => e.State == EntityState.Modified &&
                        (e.Property(x => x.DiaFechamentoFatura).IsModified || e.Property(x => x.DiaVencimentoFatura).IsModified))
            .Select(e => e.Entity.Id)
            .ToArray();

        if (compras.Count == 0 && cartoesCompletos.Length == 0)
        {
            return;
        }

        var faturasNovas = ChangeTracker.Entries<FaturaCartao>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity)
            .ToArray();

        _sincronizandoFaturas = true;
        try
        {
            await FaturaCartaoSincronizador.SincronizarAsync(
                this,
                new EscopoSincronizacaoFaturas(compras, cartoesCompletos, faturasNovas),
                DataReferencia.Hoje(_clock),
                cancellationToken);
        }
        finally
        {
            _sincronizandoFaturas = false;
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new AuditTrailEntryConfiguration());
        modelBuilder.ApplyConfiguration(new PessoaConfiguration());
        modelBuilder.ApplyConfiguration(new PessoaChavePixConfiguration());
        modelBuilder.ApplyConfiguration(new FormaPagamentoConfiguration());
        modelBuilder.ApplyConfiguration(new ContaBancariaConfiguration());
        modelBuilder.ApplyConfiguration(new CartaoConfiguration());
        modelBuilder.ApplyConfiguration(new ContaGerencialConfiguration());
        modelBuilder.ApplyConfiguration(new StatusContaConfiguration());
        modelBuilder.ApplyConfiguration(new StatusMovimentacaoConfiguration());
        modelBuilder.ApplyConfiguration(new ContaPagarConfiguration());
        modelBuilder.ApplyConfiguration(new ContaReceberConfiguration());
        modelBuilder.ApplyConfiguration(new RateioContaGerencialConfiguration());
        modelBuilder.ApplyConfiguration(new MetaOrcamentoConfiguration());
        modelBuilder.ApplyConfiguration(new MovimentacaoFinanceiraConfiguration());
        modelBuilder.ApplyConfiguration(new FaturaCartaoConfiguration());
        modelBuilder.ApplyConfiguration(new FechamentoMensalConfiguration());
        modelBuilder.ApplyConfiguration(new RegraRecorrenciaConfiguration());
        modelBuilder.ApplyConfiguration(new ImportacaoWhatsappConfiguration());
        modelBuilder.ApplyConfiguration(new ItemImportadoWhatsappConfiguration());
        modelBuilder.ApplyConfiguration(new PlanejamentoCompraConfiguration());
        modelBuilder.ApplyConfiguration(new UsuarioConfiguration());
        modelBuilder.ApplyConfiguration(new FamiliaConfiguration());
        modelBuilder.ApplyConfiguration(new MembroFamiliaConfiguration());
        modelBuilder.ApplyConfiguration(new ConviteFamiliaConfiguration());
        modelBuilder.ApplyConfiguration(new RefreshTokenConfiguration());
        modelBuilder.ApplyConfiguration(new ApiKeyConfiguration());
        modelBuilder.ApplyConfiguration(new ConfiguracaoLlmConfiguration());
        modelBuilder.ApplyConfiguration(new MuseLlmSolicitacaoConfiguration());
        modelBuilder.ApplyConfiguration(new AiConversaConfiguration());
        modelBuilder.ApplyConfiguration(new AiMensagemConfiguration());
        modelBuilder.ApplyConfiguration(new AiToolCallConfiguration());
        modelBuilder.ApplyConfiguration(new WhatsappUsuarioConfiguration());
        modelBuilder.ApplyConfiguration(new WhatsappConfigAlertaConfiguration());
        modelBuilder.ApplyConfiguration(new TransferenciaConfiguration());
        modelBuilder.ApplyConfiguration(new PlanoConfiguration());
        modelBuilder.ApplyConfiguration(new InvestimentoConfiguration());
        modelBuilder.ApplyConfiguration(new ConciliacaoConfiguration());
        modelBuilder.ApplyConfiguration(new ItemConciliacaoConfiguration());
        modelBuilder.ApplyConfiguration(new MemoriaEstabelecimentoConfiguration());
        AplicarConvencoesDeTenant(modelBuilder);
        AplicarConcorrenciaOtimista(modelBuilder);
        base.OnModelCreating(modelBuilder);
    }

    /// <summary>Nome da propriedade-sombra usada como token de optimistic concurrency.</summary>
    internal const string ConcurrencyStampProperty = "ConcurrencyStamp";

    /// <summary>Entidades financeiras protegidas por optimistic concurrency.</summary>
    private static readonly Type[] TiposComConcorrencia =
    [
        typeof(ContaPagar),
        typeof(ContaReceber),
        typeof(FaturaCartao),
        typeof(MovimentacaoFinanceira)
    ];

    /// <summary>
    /// Ativa optimistic concurrency nas entidades financeiras via uma propriedade-sombra
    /// <c>ConcurrencyStamp</c> (Guid) que é renovada a cada gravação. Assim, duas
    /// liquidações/estornos concorrentes sobre a mesma conta fazem o segundo SaveChanges
    /// falhar com <see cref="DbUpdateConcurrencyException"/>, prevenindo pagamentos e
    /// movimentações duplicados. Agnóstico de provedor (funciona em PostgreSQL e SQLite).
    /// </summary>
    private static void AplicarConcorrenciaOtimista(ModelBuilder modelBuilder)
    {
        foreach (var tipo in TiposComConcorrencia)
        {
            modelBuilder.Entity(tipo)
                .Property<Guid>(ConcurrencyStampProperty)
                .IsConcurrencyToken();
        }
    }

    private void AplicarConvencoesDeTenant(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(ITenantEntity).IsAssignableFrom(entityType.ClrType))
            {
                continue;
            }

            var aplicarFiltro = typeof(AppDbContext)
                .GetMethod(nameof(AplicarFiltroDeTenant), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .MakeGenericMethod(entityType.ClrType);

            aplicarFiltro.Invoke(this, [modelBuilder]);

            modelBuilder.Entity(entityType.ClrType)
                .HasIndex(nameof(ITenantEntity.FamiliaId));
        }
    }

    private void AplicarFiltroDeTenant<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ITenantEntity
    {
        modelBuilder.Entity<TEntity>()
            .HasQueryFilter(entity => _workspaceCorrente != null && _workspaceCorrente != Guid.Empty && (Guid?)entity.FamiliaId == _workspaceCorrente);
    }

    /// <summary>
    /// Gera um novo valor de <c>ConcurrencyStamp</c> para cada entidade financeira inserida ou
    /// alterada. Como o token é marcado como concorrência, o EF usa o valor ORIGINAL na cláusula
    /// WHERE do UPDATE; se outra transação já o alterou, 0 linhas são afetadas e o EF lança
    /// <see cref="DbUpdateConcurrencyException"/>.
    /// </summary>
    private void RenovarConcurrencyStamps()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            if (Array.IndexOf(TiposComConcorrencia, entry.Entity.GetType()) < 0)
            {
                continue;
            }

            entry.Property(ConcurrencyStampProperty).CurrentValue = Guid.NewGuid();
        }
    }

    private void PrepareAuditableEntities()
    {
        var utcNow = _clock.UtcNow;
        var userId = _currentUser.UserEmail ?? _currentUser.UserId;

        var auditableEntries = ChangeTracker
            .Entries<AuditableEntity>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        if (auditableEntries.Count == 0)
        {
            return;
        }

        foreach (var entry in auditableEntries)
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.StampCreation(utcNow, userId);

                if (entry.Entity is ITenantEntity tenantEntity
                    && tenantEntity.FamiliaId == Guid.Empty
                    && _workspaceCorrente.HasValue)
                {
                    tenantEntity.AtribuirFamilia(_workspaceCorrente.Value);
                }
            }

            if (entry.State == EntityState.Added)
            {
                AuditTrailEntries.Add(CriarAuditTrail(entry, utcNow, userId));
            }

            if (entry.State == EntityState.Modified)
            {
                entry.Entity.StampUpdate(utcNow, userId);
                AuditTrailEntries.Add(CriarAuditTrail(entry, utcNow, userId));
            }

            if (entry.State == EntityState.Deleted)
            {
                AuditTrailEntries.Add(CriarAuditTrail(entry, utcNow, userId));
            }
        }
    }

    private static AuditTrailEntry CriarAuditTrail(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<AuditableEntity> entry,
        DateTime occurredAtUtc,
        string? userId)
    {
        var entityName = entry.Entity.GetType().Name;

        // Estado anterior: existe para Modified e Deleted (valores originais no banco).
        var beforeJson = entry.State is EntityState.Modified or EntityState.Deleted
            ? JsonSerializer.Serialize(entry.OriginalValues.Properties.ToDictionary(
                property => property.Name,
                property => entry.OriginalValues[property]))
            : null;

        // Estado posterior: existe para Added e Modified; nulo para Deleted (registro removido).
        var afterJson = entry.State is EntityState.Added or EntityState.Modified
            ? JsonSerializer.Serialize(entry.CurrentValues.Properties.ToDictionary(
                property => property.Name,
                property => entry.CurrentValues[property]))
            : null;

        var action = entry.State switch
        {
            EntityState.Added => "Created",
            EntityState.Deleted => "Deleted",
            _ => "Updated"
        };

        return AuditTrailEntry.Create(
            entityName,
            entry.Entity.Id,
            action,
            occurredAtUtc,
            userId,
            AuditTrailSerializer.Sanitize(entityName, beforeJson),
            AuditTrailSerializer.Sanitize(entityName, afterJson));
    }

    private sealed class DefaultClock : IClock
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    private sealed class AnonymousCurrentUser : ICurrentUser
    {
        public bool IsAuthenticated => false;

        public string? UserId => null;

        public string? UserEmail => null;

        public Guid? WorkspaceId => null;

        public Guid? FamiliaId => null;

        public string? Papel => null;
    }
}
