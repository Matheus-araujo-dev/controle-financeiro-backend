using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Faturas;
using ControleFinanceiro.Application.Financeiro.Fechamentos;
using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Common;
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
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace ControleFinanceiro.Infrastructure.Persistence;

public sealed class AppDbContext(
    DbContextOptions<AppDbContext> options,
    IClock? clock = null,
    ICurrentUser? currentUser = null,
    IOperacaoCorrente? operacaoCorrente = null) : DbContext(options), IAppDbContext, IDataProtectionKeyContext
{
    private readonly IOperacaoCorrente? _operacao = operacaoCorrente;
    private long _ordemDesfazer;

    /// <summary>Chaves do ASP.NET Data Protection (persistidas no banco para sobreviver a deploys).</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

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

    private string? _origemAuditoria;

    /// <inheritdoc />
    public void DefinirOrigemAuditoria(string origem)
    {
        if (!OrigemAuditoria.EhValida(origem))
        {
            throw new ArgumentException($"Origem de auditoria desconhecida: {origem}.", nameof(origem));
        }

        _origemAuditoria = origem;
    }

    /// <summary>Origem explícita (job, importação) ou o canal da requisição; sem nenhum dos dois, sistema.</summary>
    internal string OrigemAuditoriaCorrente =>
        _origemAuditoria ?? _currentUser.CanalRequisicao ?? OrigemAuditoria.Sistema;

    public DbSet<MemoriaEstabelecimento> MemoriasEstabelecimento => Set<MemoriaEstabelecimento>();

    public DbSet<AuditTrailEntry> AuditTrailEntries => Set<AuditTrailEntry>();

    /// <summary>
    /// Registra na trilha um evento de negócio que não é a alteração de um único registro (ex.: junção
    /// de cadastro duplicado), com o autor, a origem e a família correntes. Gravado no próximo SaveChanges.
    /// </summary>
    internal void RegistrarEventoAuditoria(string entityName, Guid entityId, string action, string? beforeJson, string afterJson)
    {
        AuditTrailEntries.Add(AuditTrailEntry.Create(
            entityName, entityId, action, _clock.UtcNow, _currentUser.UserEmail ?? _currentUser.UserId,
            beforeJson, afterJson, _workspaceCorrente, OrigemAuditoriaCorrente));
    }

    private int _reatribuicoesDePessoa;

    /// <summary>
    /// Propriedades que só dizem QUEM é a pessoa da conta (pagador/recebedor). Com a reatribuição
    /// aberta (junção de cadastro duplicado), uma conta de mês fechado em que SÓ estas mudaram não
    /// é recusada: valor, vencimento, status e fatura continuam iguais. Qualquer outra alteração na
    /// mesma conta segue a guarda do mês fechado normalmente.
    /// </summary>
    private static readonly HashSet<string> PropriedadesDePessoaDaConta = new(StringComparer.Ordinal)
    {
        nameof(ContaPagar.RecebedorId),
        nameof(ContaPagar.PagadorId)
    };

    /// <summary>Abre (até o Dispose) a janela de reatribuição de pessoa em competência fechada.</summary>
    internal IDisposable PermitirReatribuicaoDePessoa()
    {
        _reatribuicoesDePessoa++;
        return new Liberacao(() => _reatribuicoesDePessoa--);
    }

    private sealed class Liberacao(Action liberar) : IDisposable
    {
        private Action? _liberar = liberar;

        public void Dispose()
        {
            _liberar?.Invoke();
            _liberar = null;
        }
    }

    private bool SoReatribuiuPessoa(EntityEntry entry) =>
        _reatribuicoesDePessoa > 0 &&
        entry.State == EntityState.Modified &&
        entry.Properties.Where(p => p.IsModified)
            .All(p => PropriedadesDePessoaDaConta.Contains(p.Metadata.Name) || PropriedadeVolatil(p.Metadata.Name));

    public DbSet<RegistroDesfazer> RegistrosDesfazer => Set<RegistroDesfazer>();

    public async Task<IReadOnlyList<AuditEntryDto>> GetAuditEntriesAsync(
        string entityName,
        Guid entityId,
        CancellationToken cancellationToken)
    {
        return await AuditTrailEntries
            .AsNoTracking()
            .Where(e => e.EntityName == entityName && e.EntityId == entityId)
            .OrderBy(e => e.OccurredAtUtc)
            .Select(e => new AuditEntryDto(e.Id, e.EntityName, e.EntityId, e.Action, e.ExecutedBy, e.OccurredAtUtc, e.BeforeJson, e.AfterJson, e.Origem))
            .ToListAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<AuditEntryDto> Itens, int Total)> ConsultarAuditoriaAsync(
        FiltroAuditoria filtro,
        CancellationToken cancellationToken)
    {
        // A trilha não tem filtro global de tenant: a família vem sempre explícita no filtro.
        var query = AuditTrailEntries.AsNoTracking()
            .Where(e => e.FamiliaId == filtro.FamiliaId && filtro.EntityNames.Contains(e.EntityName));

        if (filtro.EntityId is { } entityId)
            query = query.Where(e => e.EntityId == entityId);
        if (filtro.DeUtc is { } de)
            query = query.Where(e => e.OccurredAtUtc >= de);
        if (filtro.AteUtc is { } ate)
            query = query.Where(e => e.OccurredAtUtc < ate);
        if (filtro.Autores is { Count: > 0 } autores)
            query = query.Where(e => autores.Contains(e.ExecutedBy));
        if (!string.IsNullOrWhiteSpace(filtro.Origem))
            query = filtro.Origem == OrigemAuditoria.Sistema
                ? query.Where(e => e.Origem == null || e.Origem == OrigemAuditoria.Sistema)
                : query.Where(e => e.Origem == filtro.Origem);
        if (!string.IsNullOrWhiteSpace(filtro.Action))
            query = query.Where(e => e.Action == filtro.Action);

        var total = await query.CountAsync(cancellationToken);
        var itens = await query
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.Id)
            .Skip(filtro.Skip)
            .Take(filtro.Take)
            .Select(e => new AuditEntryDto(e.Id, e.EntityName, e.EntityId, e.Action, e.ExecutedBy, e.OccurredAtUtc, e.BeforeJson, e.AfterJson, e.Origem))
            .ToListAsync(cancellationToken);
        return (itens, total);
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

    public DbSet<ParticipanteConta> ParticipantesConta => Set<ParticipanteConta>();

    public DbSet<MetaOrcamento> MetasOrcamento => Set<MetaOrcamento>();

    public DbSet<MovimentacaoFinanceira> MovimentacoesFinanceiras => Set<MovimentacaoFinanceira>();

    public DbSet<FaturaCartao> FaturasCartao => Set<FaturaCartao>();

    public DbSet<RegraRecorrencia> RegrasRecorrencia => Set<RegraRecorrencia>();

    public DbSet<Transferencia> Transferencias => Set<Transferencia>();

    public DbSet<Plano> Planos => Set<Plano>();

    public DbSet<ChaveIdempotencia> ChavesIdempotencia => Set<ChaveIdempotencia>();

    public DbSet<Investimento> Investimentos => Set<Investimento>();

    public DbSet<FechamentoMensal> FechamentosMensais => Set<FechamentoMensal>();

    public DbSet<ImportacaoWhatsapp> ImportacoesWhatsapp => Set<ImportacaoWhatsapp>();

    public DbSet<ItemImportadoWhatsapp> ItensImportadosWhatsapp => Set<ItemImportadoWhatsapp>();

    public DbSet<PlanejamentoCompra> ComprasPlanejadas => Set<PlanejamentoCompra>();

    public DbSet<AiConversa> AiConversas => Set<AiConversa>();

    public DbSet<AiMensagem> AiMensagens => Set<AiMensagem>();

    public DbSet<WhatsappMensagemRecebida> WhatsappMensagensRecebidas => Set<WhatsappMensagemRecebida>();

    public DbSet<AiToolCall> AiToolCalls => Set<AiToolCall>();

    public DbSet<WhatsappUsuario> WhatsappUsuarios => Set<WhatsappUsuario>();

    public DbSet<WhatsappConfigAlerta> WhatsappConfigAlertas => Set<WhatsappConfigAlerta>();

    public DbSet<AlertaWhatsappEnviado> AlertasWhatsappEnviados => Set<AlertaWhatsappEnviado>();

    public DbSet<ConfiguracaoNotificacao> ConfiguracoesNotificacao => Set<ConfiguracaoNotificacao>();
    public DbSet<PreferenciaAlerta> PreferenciasAlerta => Set<PreferenciaAlerta>();

    public DbSet<ConfiguracaoLlm> ConfiguracoesLlm => Set<ConfiguracaoLlm>();
    public DbSet<ConsumoLlmDiario> ConsumosLlmDiarios => Set<ConsumoLlmDiario>();
    public DbSet<ConfirmacaoAgente> ConfirmacoesAgente => Set<ConfirmacaoAgente>();

    public DbSet<MuseLlmSolicitacao> MuseLlmSolicitacoes => Set<MuseLlmSolicitacao>();

    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();

    public DbSet<AlertaDigitalEnviado> AlertasDigitaisEnviados => Set<AlertaDigitalEnviado>();

    public DbSet<Anexo> Anexos => Set<Anexo>();

    public DbSet<AnexoVinculo> AnexoVinculos => Set<AnexoVinculo>();

    public DbSet<Domain.Conciliacao.Conciliacao> Conciliacoes => Set<Domain.Conciliacao.Conciliacao>();

    public DbSet<ItemConciliacao> ItensConciliacao => Set<ItemConciliacao>();

    public DbSet<ImportacaoFatura> ImportacoesFatura => Set<ImportacaoFatura>();

    public DbSet<Usuario> Usuarios => Set<Usuario>();

    public DbSet<Familia> Familias => Set<Familia>();

    public DbSet<MembroFamilia> MembrosFamilia => Set<MembroFamilia>();

    public DbSet<ConviteFamilia> ConvitesFamilia => Set<ConviteFamilia>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    /// <summary>
    /// Versão síncrona: só o repositório de chaves do Data Protection (EF Core) a usa, e ele não tem
    /// alternativa assíncrona. As guardas consultam o banco de forma assíncrona; aqui são aguardadas
    /// de forma bloqueante (R2-BE-18, mantido de propósito). O código do produto usa SaveChangesAsync.
    /// </summary>
    public override int SaveChanges()
    {
        GarantirCompetenciasAbertasAsync(CancellationToken.None).GetAwaiter().GetResult();
        SincronizarFaturasCartaoAsync(CancellationToken.None).GetAwaiter().GetResult();
        SincronizarPlanosAsync(CancellationToken.None).GetAwaiter().GetResult();
        AjustarCotasDeParticipantesAsync(CancellationToken.None).GetAwaiter().GetResult();
        MarcarContasComRateioAlterado();
        PrepareAuditableEntities();
        RegistrarParaDesfazer();
        RenovarConcurrencyStamps();
        return base.SaveChanges();
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await GarantirCompetenciasAbertasAsync(cancellationToken);
        await SincronizarFaturasCartaoAsync(cancellationToken);
        await SincronizarPlanosAsync(cancellationToken);
        await AjustarCotasDeParticipantesAsync(cancellationToken);
        MarcarContasComRateioAlterado();
        PrepareAuditableEntities();
        RegistrarParaDesfazer();
        RenovarConcurrencyStamps();
        return await base.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// R2-BE-08: a conta a pagar gerada por uma parcela de plano mantém o plano coerente em qualquer
    /// caminho de escrita (tela, lote, agente, conciliação): pagar conta o aporte, estornar desfaz o
    /// aporte, cancelar ou excluir devolve a parcela.
    /// </summary>
    private async Task SincronizarPlanosAsync(CancellationToken cancellationToken)
    {
        foreach (var entry in ChangeTracker.Entries<ContaPagar>().ToList())
        {
            if (entry.State is not (EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            var planoId = entry.Property(x => x.PlanoId).OriginalValue ?? entry.Entity.PlanoId;
            if (!planoId.HasValue)
            {
                continue;
            }

            var statusAntes = entry.Property(x => x.StatusContaId).OriginalValue;
            Guid? statusDepois = entry.State == EntityState.Deleted ? null : entry.Entity.StatusContaId;
            if (statusAntes == statusDepois)
            {
                continue;
            }

            var pagaAntes = statusAntes == StatusConta.LiquidadaId;
            var pagaDepois = statusDepois == StatusConta.LiquidadaId;
            var ativaAntes = statusAntes != StatusConta.CanceladaId;
            var ativaDepois = statusDepois.HasValue && statusDepois != StatusConta.CanceladaId;
            if (pagaAntes == pagaDepois && ativaAntes == ativaDepois)
            {
                continue;
            }

            var plano = await Planos.FindAsync([planoId.Value], cancellationToken);
            if (plano is null)
            {
                continue;
            }

            if (pagaAntes && !pagaDepois)
            {
                plano.EstornarAportePago(entry.Property(x => x.ValorOriginal).OriginalValue);
            }
            else if (!pagaAntes && pagaDepois)
            {
                plano.RegistrarAportePago(entry.Entity.ValorOriginal);
            }

            if (ativaAntes && !ativaDepois)
            {
                plano.ReverterParcela();
            }
        }
    }

    private static readonly HashSet<string> PropriedadesDeItemDeFatura =
    [
        nameof(ContaPagar.CartaoId),
        nameof(ContaPagar.DataVencimento),
        nameof(ContaPagar.ValorLiquido),
        nameof(ContaPagar.StatusContaId),
        // Ir para a lixeira ou voltar dela tira/devolve a compra da fatura.
        nameof(ContaPagar.ExcluidoEmUtc)
    ];

    private bool _sincronizandoFaturas;

    /// <summary>
    /// INT-29: contas a pagar/receber incluídas, alteradas ou excluídas não podem vencer (antes ou
    /// depois da alteração) num mês fechado. A ativação de ocorrência futura pelo worker fica de fora.
    /// </summary>
    private async Task GarantirCompetenciasAbertasAsync(CancellationToken cancellationToken)
    {
        if (!_workspaceCorrente.HasValue || _workspaceCorrente == Guid.Empty)
        {
            return;
        }

        var vencimentos = new List<DateOnly>();
        Coletar(ChangeTracker.Entries<ContaPagar>(), x => x.DataVencimento, x => x.StatusContaId, x => x.FamiliaId);
        Coletar(ChangeTracker.Entries<ContaReceber>(), x => x.DataVencimento, x => x.StatusContaId, x => x.FamiliaId);
        if (vencimentos.Count == 0)
        {
            return;
        }

        await CompetenciaFechadaGuarda.GarantirAbertasAsync(this, vencimentos, cancellationToken);

        void Coletar<T>(IEnumerable<EntityEntry<T>> entries, Func<T, DateOnly> vencimento, Func<T, Guid> status, Func<T, Guid> familia)
            where T : class
        {
            foreach (var entry in entries)
            {
                if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted) ||
                    (familia(entry.Entity) != Guid.Empty && familia(entry.Entity) != _workspaceCorrente))
                {
                    continue;
                }

                if (entry.State == EntityState.Modified &&
                    entry.Property<Guid>(nameof(ContaPagar.StatusContaId)).OriginalValue == StatusConta.FuturoId)
                {
                    continue;
                }

                // Junção de cadastro duplicado: trocar só a pessoa não mexe em valores do mês fechado.
                if (SoReatribuiuPessoa(entry))
                {
                    continue;
                }

                vencimentos.Add(vencimento(entry.Entity));
                if (entry.State != EntityState.Added)
                {
                    vencimentos.Add(entry.Property<DateOnly>(nameof(ContaPagar.DataVencimento)).OriginalValue);
                }
            }
        }
    }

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
                entry.State == EntityState.Deleted || entry.Entity.ExcluidoEmUtc.HasValue,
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
        // Todas as IEntityTypeConfiguration do assembly: a lista manual deixava seis de fora (INT-21).
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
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
        typeof(MovimentacaoFinanceira),
        // INT-34: adiantar parcela em duplo clique não pode gravar a mesma parcela duas vezes.
        typeof(Plano)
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

            if (typeof(TenantEntityExcluivel).IsAssignableFrom(entityType.ClrType))
            {
                typeof(AppDbContext)
                    .GetMethod(nameof(AplicarFiltroDeLixeira), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .MakeGenericMethod(entityType.ClrType)
                    .Invoke(null, [modelBuilder]);
            }

            // R2-BE-36: um índice composto (sem filtro) que começa por FamiliaId já atende às consultas
            // só por família; o índice isolado seria custo de escrita sem ganho.
            var jaTemIndicePorFamilia = entityType.GetIndexes().Any(i =>
                i.Properties[0].Name == nameof(ITenantEntity.FamiliaId) && i.GetFilter() is null);
            if (!jaTemIndicePorFamilia)
            {
                modelBuilder.Entity(entityType.ClrType)
                    .HasIndex(nameof(ITenantEntity.FamiliaId));
            }
        }
    }

    private void AplicarFiltroDeTenant<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ITenantEntity
    {
        modelBuilder.Entity<TEntity>()
            .HasQueryFilter(FiltrosConsulta.Tenant, entity => _workspaceCorrente != null && _workspaceCorrente != Guid.Empty && (Guid?)entity.FamiliaId == _workspaceCorrente);
    }

    /// <summary>Lixeira: o que foi excluído some das consultas até ser restaurado ou expurgado.</summary>
    private static void AplicarFiltroDeLixeira<TEntity>(ModelBuilder modelBuilder)
        where TEntity : TenantEntityExcluivel
    {
        modelBuilder.Entity<TEntity>()
            .HasQueryFilter(FiltrosConsulta.Lixeira, entity => entity.ExcluidoEmUtc == null);
        modelBuilder.Entity<TEntity>().HasIndex(nameof(ITenantEntity.FamiliaId), nameof(TenantEntityExcluivel.ExcluidoEmUtc));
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

    /// <summary>
    /// Conta única dividida: as cotas dos participantes precisam fechar o valor líquido da conta em
    /// qualquer caminho que o altere (edição, liquidação com ajuste, conciliação, agente). Quando o
    /// valor muda e as cotas não foram substituídas na mesma gravação, elas são redistribuídas
    /// proporcionalmente (regra em <see cref="CotasParticipantes"/>).
    /// </summary>
    private async Task AjustarCotasDeParticipantesAsync(CancellationToken cancellationToken)
    {
        var alteradas = new Dictionary<Guid, (decimal Valor, Guid? PrincipalId)>();
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State != EntityState.Modified || entry.Entity is not (ContaPagar or ContaReceber))
                continue;
            var valor = entry.Property(nameof(ContaPagar.ValorLiquido));
            if (valor.IsModified && (decimal)valor.OriginalValue! != (decimal)valor.CurrentValue!)
                alteradas[((Entity)entry.Entity).Id] = entry.Entity is ContaPagar pagar
                    ? (pagar.ValorLiquido, pagar.PagadorId)
                    : (((ContaReceber)entry.Entity).ValorLiquido, ((ContaReceber)entry.Entity).PagadorId);
        }

        if (alteradas.Count == 0)
            return;

        var substituidas = ChangeTracker.Entries<ParticipanteConta>()
            .Where(e => e.State is EntityState.Added or EntityState.Deleted)
            .Select(e => e.Entity.ContaPagarId ?? e.Entity.ContaReceberId)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToHashSet();
        var ids = alteradas.Keys.Where(id => !substituidas.Contains(id)).ToArray();
        if (ids.Length == 0)
            return;

        var participantes = await ParticipantesConta
            .Where(p => (p.ContaPagarId.HasValue && ids.Contains(p.ContaPagarId.Value)) ||
                        (p.ContaReceberId.HasValue && ids.Contains(p.ContaReceberId.Value)))
            .ToListAsync(cancellationToken);

        foreach (var grupo in participantes.GroupBy(p => (p.ContaPagarId ?? p.ContaReceberId)!.Value))
        {
            var (novoValor, principalId) = alteradas[grupo.Key];
            // O principal fica em primeiro: é ele quem absorve o centavo do arredondamento.
            var cotas = grupo.OrderByDescending(p => p.PessoaId == principalId).ThenBy(p => p.PessoaId).ToArray();
            var referencia = cotas.Select(p => new CotaParticipante(p.PessoaId, p.Valor, p.Percentual)).ToArray();
            var novas = CotasParticipantes.Proporcionais(referencia, referencia.Sum(c => c.Valor), novoValor);
            for (var i = 0; i < cotas.Length; i++)
                cotas[i].AjustarValor(novas[i].Valor, novoValor);
        }
    }

    /// <summary>
    /// R2-BE-17: os rateios não são mapeados na conta (<c>Ignore(Rateios)</c>); quando só eles mudam,
    /// a conta rastreada continuaria "Unchanged" e a gravação não renovaria o token de concorrência
    /// nem a data de alteração. Marca só <c>UpdatedAtUtc</c>, em vez de forçar a linha inteira como
    /// modificada (o que inflava o UPDATE e a trilha de auditoria).
    /// </summary>
    private void MarcarContasComRateioAlterado()
    {
        var contaIds = ChangeTracker.Entries<RateioContaGerencial>()
            .Where(e => e.State is EntityState.Added or EntityState.Deleted or EntityState.Modified)
            .Select(e => e.Entity.ContaPagarId ?? e.Entity.ContaReceberId)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .ToHashSet();
        if (contaIds.Count == 0)
        {
            return;
        }

        foreach (var entry in ChangeTracker.Entries<AuditableEntity>())
        {
            if (entry.State == EntityState.Unchanged && entry.Entity is ContaPagar or ContaReceber &&
                contaIds.Contains(entry.Entity.Id))
            {
                entry.Property(nameof(AuditableEntity.UpdatedAtUtc)).IsModified = true;
            }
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

        ValidarWorkspaceDasNovasEntidades(auditableEntries);

        if (auditableEntries.Count == 0)
        {
            return;
        }

        foreach (var entry in auditableEntries)
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.StampCreation(utcNow, userId);
            }

            if (entry.State == EntityState.Modified)
            {
                entry.Entity.StampUpdate(utcNow, userId);
            }

            if (!EntidadesSemAuditoria.Contains(entry.Entity.GetType().Name))
            {
                AuditTrailEntries.Add(CriarAuditTrail(entry, utcNow, userId, OrigemAuditoriaCorrente));
            }
        }
    }

    private static readonly HashSet<string> PropriedadesVolateis = new(StringComparer.Ordinal)
    {
        nameof(AuditableEntity.CreatedAtUtc),
        nameof(AuditableEntity.CreatedBy),
        nameof(AuditableEntity.UpdatedAtUtc),
        nameof(AuditableEntity.UpdatedBy),
        ConcurrencyStampProperty
    };

    internal static bool PropriedadeVolatil(string nome) => PropriedadesVolateis.Contains(nome);

    /// <summary>
    /// Com uma operação aberta (<see cref="IOperacaoCorrente"/>), guarda o antes/depois de tudo o que
    /// esta gravação muda, para o "Desfazer". Sem mascaramento, mas expurgado em minutos.
    /// </summary>
    private void RegistrarParaDesfazer()
    {
        if (_operacao?.Id is not { } operacaoId)
        {
            return;
        }

        var agora = _clock.UtcNow;
        var entradas = ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(e => e.Entity is not (RegistroDesfazer or AuditTrailEntry or DataProtectionKey or ChaveIdempotencia)
                        && !EntidadesSemAuditoria.Contains(e.Entity.GetType().Name))
            .ToList();

        foreach (var entry in entradas)
        {
            var chave = entry.Metadata.FindPrimaryKey();
            if (chave is not { Properties.Count: 1 } || chave.Properties[0].ClrType != typeof(Guid))
            {
                continue;
            }

            var propriedades = entry.State == EntityState.Modified
                ? entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata).ToList()
                : entry.Metadata.GetProperties().ToList();
            if (propriedades.Count == 0)
            {
                continue;
            }

            string? antes = entry.State is EntityState.Modified or EntityState.Deleted
                ? JsonSerializer.Serialize(propriedades.ToDictionary(p => p.Name, p => entry.OriginalValues[p]))
                : null;
            string? depois = entry.State is EntityState.Added or EntityState.Modified
                ? JsonSerializer.Serialize(propriedades.ToDictionary(p => p.Name, p => entry.CurrentValues[p]))
                : null;
            var familia = entry.Entity is ITenantEntity tenant && tenant.FamiliaId != Guid.Empty
                ? tenant.FamiliaId
                : _workspaceCorrente;

            RegistrosDesfazer.Add(RegistroDesfazer.Criar(
                operacaoId,
                familia,
                ++_ordemDesfazer,
                entry.Metadata.Name,
                (Guid)entry.Property(chave.Properties[0].Name).CurrentValue!,
                entry.State switch { EntityState.Added => "Created", EntityState.Deleted => "Deleted", _ => "Updated" },
                antes,
                depois,
                agora));
            _operacao.MarcarRegistro();
        }
    }

    /// <summary>
    /// SEG-11: entidades de volume ou de credencial não vão para a auditoria — mensagens e chamadas
    /// do agente, sessões, solicitações ao LLM com payload, confirmações e contadores de consumo.
    /// </summary>
    internal static readonly HashSet<string> EntidadesSemAuditoria = new(StringComparer.Ordinal)
    {
        nameof(AiMensagem),
        nameof(AiToolCall),
        nameof(RefreshToken),
        nameof(MuseLlmSolicitacao),
        nameof(ConfirmacaoAgente),
        nameof(ConsumoLlmDiario)
    };

    /// <summary>
    /// SEG-30: entidade de tenant incluída precisa sair com o workspace corrente. Gravar com
    /// FamiliaId vazio deixa a linha invisível para todos; gravar em outro workspace vaza dados.
    /// </summary>
    private void ValidarWorkspaceDasNovasEntidades(
        IEnumerable<Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<AuditableEntity>> entradas)
    {
        foreach (var entry in entradas)
        {
            if (entry.State != EntityState.Added || entry.Entity is not ITenantEntity tenant)
            {
                continue;
            }

            if (tenant.FamiliaId == Guid.Empty && _workspaceCorrente is { } workspace && workspace != Guid.Empty)
            {
                tenant.AtribuirFamilia(workspace);
            }

            if (tenant.FamiliaId == Guid.Empty)
            {
                throw new InvalidOperationException(
                    $"{entry.Entity.GetType().Name} incluída sem workspace: defina o workspace corrente antes de gravar.");
            }

            if (_workspaceCorrente is { } corrente && corrente != Guid.Empty && tenant.FamiliaId != corrente)
            {
                throw new InvalidOperationException(
                    $"{entry.Entity.GetType().Name} incluída em um workspace diferente do corrente.");
            }
        }
    }

    private static AuditTrailEntry CriarAuditTrail(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<AuditableEntity> entry,
        DateTime occurredAtUtc,
        string? userId,
        string origem)
    {
        var entityName = entry.Entity.GetType().Name;

        // Em Modified, só as propriedades alteradas entram (SEG-11); Added e Deleted levam o registro.
        var propriedades = entry.State == EntityState.Modified
            ? entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata).ToList()
            : entry.Metadata.GetProperties().ToList();

        // Estado anterior: existe para Modified e Deleted (valores originais no banco).
        var beforeJson = entry.State is EntityState.Modified or EntityState.Deleted
            ? JsonSerializer.Serialize(propriedades.ToDictionary(
                property => property.Name,
                property => entry.OriginalValues[property]))
            : null;

        // Estado posterior: existe para Added e Modified; nulo para Deleted (registro removido).
        var afterJson = entry.State is EntityState.Added or EntityState.Modified
            ? JsonSerializer.Serialize(propriedades.ToDictionary(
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
            AuditTrailSerializer.Sanitize(entityName, afterJson),
            FamiliaDoRegistro(entry),
            origem);
    }

    /// <summary>Família dona do registro auditado: a coluna FamiliaId da entidade ou a própria família.</summary>
    private static Guid? FamiliaDoRegistro(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<AuditableEntity> entry)
    {
        if (entry.Entity is Familia familia)
        {
            return familia.Id;
        }

        var propriedade = entry.Metadata.FindProperty(nameof(ITenantEntity.FamiliaId));
        if (propriedade is null)
        {
            return null;
        }

        var valor = entry.State == EntityState.Deleted
            ? entry.OriginalValues[propriedade]
            : entry.CurrentValues[propriedade];
        return valor is Guid id && id != Guid.Empty ? id : null;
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
