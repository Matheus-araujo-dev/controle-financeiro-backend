using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ControleFinanceiro.Infrastructure.Persistence;

/// <summary>
/// Desfaz uma operação recente a partir dos <see cref="RegistroDesfazer"/>, do último para o primeiro:
/// criação vira exclusão definitiva, alteração volta aos valores anteriores (ir para a lixeira é uma
/// alteração — desfazer restaura) e exclusão definitiva recria o registro. Antes de mexer em cada
/// registro confere que ele ainda está como a operação o deixou; se algo mudou depois, recusa tudo.
/// </summary>
public sealed class DesfazerOperacaoService(AppDbContext db, IClock clock, IOperacaoCorrente operacao) : IDesfazerOperacao
{
    public async Task<ResultadoDesfazer> DesfazerAsync(Guid operacaoId, CancellationToken cancellationToken)
    {
        var familia = db.WorkspaceCorrente;
        var registros = await db.RegistrosDesfazer
            .Where(r => r.OperacaoId == operacaoId && r.FamiliaId == familia)
            .OrderByDescending(r => r.Ordem)
            .ToListAsync(cancellationToken);
        if (registros.Count == 0)
        {
            throw new KeyNotFoundException("Operação não encontrada ou sem nada para desfazer.");
        }

        if (registros.Any(r => r.DesfeitoEmUtc.HasValue))
        {
            throw ValidationExceptionFactory.Create("operacaoId", "Esta operação já foi desfeita.");
        }

        var agora = clock.UtcNow;
        if (agora - registros.Max(r => r.OcorridoEmUtc) > IDesfazerOperacao.Prazo)
        {
            throw ValidationExceptionFactory.Create("operacaoId", "O prazo para desfazer esta operação terminou.");
        }

        using var _ = operacao.Suspender();
        return await new AtomicOperation(db).ExecutarAsync(async () =>
        {
            foreach (var registro in registros)
            {
                await ReverterAsync(registro, cancellationToken);
            }

            await GravarAsync(cancellationToken);
            foreach (var registro in registros)
            {
                registro.MarcarDesfeito(agora);
            }

            await db.SaveChangesAsync(cancellationToken);
            var entidades = registros.Select(r => r.EntidadeId).Distinct().Count();
            return new ResultadoDesfazer(operacaoId, entidades,
                entidades == 1 ? "Operação desfeita." : $"Operação desfeita ({entidades} registros).");
        }, cancellationToken);
    }

    public Task<int> RemoverAnterioresAsync(DateTime limiteUtc, CancellationToken cancellationToken) =>
        db.RegistrosDesfazer.Where(r => r.OcorridoEmUtc < limiteUtc).ExecuteDeleteAsync(cancellationToken);

    private async Task GravarAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            throw ValidationExceptionFactory.Create("operacaoId",
                "Não foi possível desfazer: outros registros passaram a depender do que esta operação gravou. " +
                $"({ex.InnerException?.Message ?? ex.Message})");
        }
    }

    private async Task ReverterAsync(RegistroDesfazer registro, CancellationToken cancellationToken)
    {
        var tipo = db.Model.FindEntityType(registro.Entidade)
            ?? throw new InvalidOperationException($"Tipo {registro.Entidade} desconhecido.");
        var entidade = await CarregarAsync(tipo, registro.EntidadeId, cancellationToken);
        var rotulo = tipo.ClrType.Name;

        switch (registro.Acao)
        {
            case "Created":
                if (entidade is null)
                {
                    throw Alterado(rotulo);
                }

                GarantirInalterado(db.Entry(entidade), registro.DepoisJson, rotulo);
                db.Remove(entidade);
                break;

            case "Updated":
                if (entidade is null)
                {
                    throw Alterado(rotulo);
                }

                var entry = db.Entry(entidade);
                GarantirInalterado(entry, registro.DepoisJson, rotulo);
                foreach (var (nome, valor) in Valores(tipo, registro.AntesJson))
                {
                    entry.Property(nome).CurrentValue = valor;
                }

                break;

            case "Deleted":
                if (entidade is not null)
                {
                    throw Alterado(rotulo);
                }

                var instancia = Activator.CreateInstance(tipo.ClrType, nonPublic: true)
                    ?? throw new InvalidOperationException($"Não foi possível recriar {rotulo}.");
                var nova = db.Entry(instancia);
                foreach (var (nome, valor) in Valores(tipo, registro.AntesJson, incluirVolateis: true))
                {
                    nova.Property(nome).CurrentValue = valor;
                }

                nova.State = EntityState.Added;
                break;
        }
    }

    private static Exception Alterado(string rotulo) =>
        ValidationExceptionFactory.Create("operacaoId",
            $"Não foi possível desfazer: um registro ({rotulo}) foi alterado depois desta operação. Atualize a tela e ajuste manualmente.");

    private static void GarantirInalterado(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, string? depoisJson, string rotulo)
    {
        foreach (var (nome, valor) in Valores(entry.Metadata, depoisJson))
        {
            if (!Equals(Normalizar(entry.Property(nome).CurrentValue), Normalizar(valor)))
            {
                throw Alterado(rotulo);
            }
        }
    }

    /// <summary>O PostgreSQL guarda datas com precisão de microssegundos; o .NET, de 100 ns.</summary>
    private static object? Normalizar(object? valor) => valor switch
    {
        DateTime data => new DateTime(data.Ticks - data.Ticks % 10, data.Kind),
        DateTimeOffset data => new DateTimeOffset(data.Ticks - data.Ticks % 10, data.Offset),
        _ => valor
    };

    private static IEnumerable<(string Nome, object? Valor)> Valores(IReadOnlyEntityType tipo, string? json, bool incluirVolateis = false)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            yield break;
        }

        using var documento = JsonDocument.Parse(json);
        foreach (var campo in documento.RootElement.EnumerateObject())
        {
            if (!incluirVolateis && AppDbContext.PropriedadeVolatil(campo.Name))
            {
                continue;
            }

            var propriedade = tipo.FindProperty(campo.Name);
            if (propriedade is null)
            {
                continue;
            }

            yield return (campo.Name, campo.Value.Deserialize(propriedade.ClrType));
        }
    }

    private async Task<object?> CarregarAsync(IEntityType tipo, Guid id, CancellationToken cancellationToken)
    {
        var rastreada = db.ChangeTracker.Entries()
            .FirstOrDefault(e => e.Metadata == tipo && Equals(e.Property("Id").CurrentValue, id));
        if (rastreada is not null)
        {
            return rastreada.State is EntityState.Deleted or EntityState.Detached ? null : rastreada.Entity;
        }

        var metodo = typeof(DesfazerOperacaoService)
            .GetMethod(nameof(CarregarTipadoAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .MakeGenericMethod(tipo.ClrType);
        return await (Task<object?>)metodo.Invoke(this, [id, cancellationToken])!;
    }

    private async Task<object?> CarregarTipadoAsync<T>(Guid id, CancellationToken cancellationToken)
        where T : class =>
        await db.Set<T>()
            .IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .FirstOrDefaultAsync(e => EF.Property<Guid>(e, "Id") == id, cancellationToken);
}
