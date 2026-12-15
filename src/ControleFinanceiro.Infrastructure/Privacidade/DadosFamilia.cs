using System.Reflection;
using ControleFinanceiro.Application.Privacidade;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.Infrastructure.Armazenamento;
using ControleFinanceiro.Infrastructure.Persistence;
using ControleFinanceiro.SharedKernel.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ControleFinanceiro.Infrastructure.Privacidade;

/// <summary>
/// Exportação e expurgo de uma família dirigidos pelo modelo do EF: valem para toda entidade com a
/// coluna <c>FamiliaId</c>, então uma tabela nova entra sozinha (e os testes de LGPD a cobrem).
/// As tabelas filhas sem <c>FamiliaId</c> (mensagens do assistente, chaves Pix) saem pela cascata
/// do banco quando a linha mãe é apagada.
/// </summary>
public sealed class DadosFamilia(AppDbContext db) : IDadosFamilia
{
    private const string ColunaFamilia = nameof(ITenantEntity.FamiliaId);

    /// <summary>Marcador gravado no autor das linhas de auditoria de uma família expurgada.</summary>
    public const string AutorAnonimizado = "anonimizado";

    /// <summary>
    /// Fora da exportação da família: credenciais e artefatos técnicos, conteúdo binário e os dados
    /// pessoais de cada membro (vão na exportação pessoal de cada um).
    /// </summary>
    private static readonly HashSet<Type> ForaDaExportacao =
    [
        typeof(ArquivoArmazenado),
        typeof(Domain.Common.ChaveIdempotencia),
        typeof(MuseLlmSolicitacao),
        typeof(ConfirmacaoAgente),
        typeof(AiConversa),
        typeof(PushSubscription),
        typeof(ConfiguracaoNotificacao),
        typeof(PreferenciaAlerta),
        typeof(WhatsappUsuario),
        typeof(WhatsappConfigAlerta),
        typeof(WhatsappMensagemRecebida),
        typeof(MembroFamilia),
    ];

    /// <summary>Colunas que nunca saem na exportação (segredos, hashes e controle interno).</summary>
    private static readonly string[] TrechosDeColunaOmitida =
        ["Hash", "Token", "ChaveProtegida", "ConcurrencyStamp", "Senha", "Segredo"];

    private IEnumerable<IEntityType> EntidadesDaFamilia() =>
        db.Model.GetEntityTypes()
            .Where(e => !e.IsOwned()
                && e.ClrType != typeof(Familia)
                && e.FindProperty(ColunaFamilia)?.ClrType == typeof(Guid)
                && e.GetTableName() is not null);

    public async Task<IReadOnlyList<TabelaExportada>> LerParaExportacaoAsync(Guid familiaId, CancellationToken cancellationToken)
    {
        var tabelas = new List<TabelaExportada>();
        var leitor = typeof(DadosFamilia).GetMethod(nameof(LerAsync), BindingFlags.Instance | BindingFlags.NonPublic)!;

        foreach (var entidade in EntidadesDaFamilia().OrderBy(e => e.GetTableName(), StringComparer.Ordinal))
        {
            if (ForaDaExportacao.Contains(entidade.ClrType))
            {
                continue;
            }

            var tarefa = (Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>>)leitor
                .MakeGenericMethod(entidade.ClrType)
                .Invoke(this, [entidade, familiaId, cancellationToken])!;
            tabelas.Add(new TabelaExportada(entidade.GetTableName()!.ToLowerInvariant(), await tarefa));
        }

        return tabelas;
    }

    private async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> LerAsync<T>(
        IEntityType entidade, Guid familiaId, CancellationToken cancellationToken)
        where T : class
    {
        var propriedades = entidade.GetProperties()
            .Where(p => !p.IsShadowProperty()
                && !TrechosDeColunaOmitida.Any(t => p.Name.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        // Sem o filtro de tenant de propósito: a família vem do chamador, que já conferiu o papel,
        // e a consulta filtra só por ela.
        var linhas = await db.Set<T>().IgnoreQueryFilters().AsNoTracking()
            .Where(e => EF.Property<Guid>(e, ColunaFamilia) == familiaId)
            .ToListAsync(cancellationToken);

        return linhas
            .Select(linha => (IReadOnlyDictionary<string, object?>)propriedades.ToDictionary(
                p => p.Name,
                p => p.GetGetter().GetClrValue(linha)))
            .ToList();
    }

    public async Task<ExpurgoFamiliaResultado> ExpurgarAsync(Guid familiaId, CancellationToken cancellationToken)
    {
        if (familiaId == Guid.Empty)
        {
            throw new ArgumentException("Família é obrigatória.", nameof(familiaId));
        }

        var familiaAtiva = await db.Familias.AsNoTracking()
            .Where(f => f.Id == familiaId)
            .Select(f => (bool?)f.Ativa)
            .FirstOrDefaultAsync(cancellationToken);
        if (familiaAtiva == true)
        {
            throw new InvalidOperationException("Só uma família desativada pode ser expurgada.");
        }

        var tabelas = OrdenarParaExclusao(EntidadesDaFamilia().ToList());

        if (db.Database.CurrentTransaction is not null)
        {
            return await ExpurgarNaTransacaoAsync(familiaId, tabelas, cancellationToken);
        }

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transacao = await db.Database.BeginTransactionAsync(cancellationToken);
            var resultado = await ExpurgarNaTransacaoAsync(familiaId, tabelas, cancellationToken);
            await transacao.CommitAsync(cancellationToken);
            return resultado;
        });
    }

    private async Task<ExpurgoFamiliaResultado> ExpurgarNaTransacaoAsync(
        Guid familiaId, IReadOnlyList<PassoDeExclusao> tabelas, CancellationToken cancellationToken)
    {
        var removidas = 0;
        foreach (var passo in tabelas)
        {
#pragma warning disable EF1002 // nomes de tabela e coluna vêm do modelo do EF; o valor é parâmetro.
            foreach (var fk in passo.ReferenciasParaAnular)
            {
                // Ciclo entre tabelas da família: solta a referência opcional antes de apagar o principal.
                var colunas = string.Join(", ", fk.Properties.Select(p => $"\"{p.GetColumnName()}\" = NULL"));
                await db.Database.ExecuteSqlRawAsync(
                    $"UPDATE {NomeQualificado(fk.DeclaringEntityType)} SET {colunas} WHERE \"{ColunaFamilia}\" = {{0}}",
                    [familiaId],
                    cancellationToken);
            }

            removidas += await db.Database.ExecuteSqlRawAsync(
                $"DELETE FROM {NomeQualificado(passo.Entidade)} WHERE \"{ColunaFamilia}\" = {{0}}",
                [familiaId],
                cancellationToken);
#pragma warning restore EF1002
        }

        // Usuário que tinha esta família como ativa escolhe outra no próximo login.
        await db.Usuarios
            .Where(u => u.FamiliaAtivaId == familiaId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.FamiliaAtivaId, (Guid?)null), cancellationToken);

        // A trilha de auditoria fica até o fim da retenção, sem autor nem conteúdo.
        var auditoria = await db.AuditTrailEntries
            .Where(a => a.FamiliaId == familiaId || (a.EntityName == nameof(Familia) && a.EntityId == familiaId))
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.ExecutedBy, AutorAnonimizado)
                .SetProperty(a => a.BeforeJson, (string?)null)
                .SetProperty(a => a.AfterJson, (string?)null), cancellationToken);

        removidas += await db.Familias.Where(f => f.Id == familiaId).ExecuteDeleteAsync(cancellationToken);
        return new ExpurgoFamiliaResultado(removidas, auditoria);
    }

    private static string NomeQualificado(IEntityType entidade)
    {
        var tabela = $"\"{entidade.GetTableName()!.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        return entidade.GetSchema() is { Length: > 0 } schema
            ? $"\"{schema.Replace("\"", "\"\"", StringComparison.Ordinal)}\".{tabela}"
            : tabela;
    }

    internal sealed record PassoDeExclusao(IEntityType Entidade, IReadOnlyList<IForeignKey> ReferenciasParaAnular);

    /// <summary>
    /// Dependentes antes dos principais (as FKs entre tabelas da família são <c>Restrict</c>).
    /// Auto-referência não conta: um único DELETE apaga pai e filhos da mesma tabela.
    /// Quando há ciclo (ex.: conta ↔ fatura), a tabela escolhida é a que só é referenciada por
    /// FKs opcionais das que faltam; essas referências são anuladas antes do DELETE.
    /// </summary>
    internal static IReadOnlyList<PassoDeExclusao> OrdenarParaExclusao(IReadOnlyCollection<IEntityType> entidades)
    {
        var conjunto = entidades.ToHashSet();
        var referencias = conjunto.ToDictionary(
            e => e,
            e => conjunto
                .Where(outra => outra != e)
                .SelectMany(outra => outra.GetForeignKeys().Where(fk => fk.PrincipalEntityType == e))
                .ToList());

        var ordem = new List<PassoDeExclusao>(conjunto.Count);
        var restantes = conjunto.OrderBy(e => e.GetTableName(), StringComparer.Ordinal).ToList();
        while (restantes.Count > 0)
        {
            List<IForeignKey> Pendentes(IEntityType e) =>
                referencias[e].Where(fk => restantes.Contains(fk.DeclaringEntityType)).ToList();

            // Livre: ninguém que ainda falte apagar depende dela.
            var proxima = restantes.FirstOrDefault(e => Pendentes(e).Count == 0);
            IReadOnlyList<IForeignKey> anular = [];
            if (proxima is null)
            {
                proxima = restantes.FirstOrDefault(e => Pendentes(e).All(fk => !fk.IsRequired))
                    ?? throw new InvalidOperationException(
                        "Ciclo de chaves estrangeiras obrigatórias entre tabelas da família: "
                        + string.Join(", ", restantes.Select(e => e.GetTableName())));
                anular = Pendentes(proxima);
            }

            ordem.Add(new PassoDeExclusao(proxima, anular));
            restantes.Remove(proxima);
        }

        return ordem;
    }
}
