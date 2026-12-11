using System.Data;
using ControleFinanceiro.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Api.BackgroundServices;

/// <summary>
/// Diagnóstico somente leitura, ligado por <c>Diagnostico:AuditoriaDedup=true</c>.
/// As migrations de deduplicação de novembro/2026 apagaram contas a pagar por SQL bruto,
/// sem passar pela auditoria. Como a criação de cada conta ficou registrada em
/// <c>audit_trail_entries</c>, dá para listar o que sumiu sem registro de exclusão e
/// classificar cada linha pelo que restou na tabela. O resultado sai no log, sem descrições.
/// </summary>
public sealed class DiagnosticoDedupService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<DiagnosticoDedupService> logger,
    IHostApplicationLifetime lifetime) : IHostedService
{
    public const string Sql = """
        WITH ultimo AS (
            SELECT DISTINCT ON (a."EntityId")
                   a."EntityId" AS id, a."AfterJson"::jsonb AS j
            FROM audit_trail_entries a
            WHERE a."EntityName" = 'ContaPagar'
              AND a."AfterJson" IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM contas_pagar c WHERE c."Id" = a."EntityId")
              AND NOT EXISTS (
                  SELECT 1 FROM audit_trail_entries d
                  WHERE d."EntityName" = 'ContaPagar' AND d."EntityId" = a."EntityId" AND d."Action" = 'Deleted')
            ORDER BY a."EntityId", a."OccurredAtUtc" DESC
        ),
        removidas AS (
            SELECT id,
                   NULLIF(j->>'CartaoId', '')::uuid        AS cartao_id,
                   NULLIF(j->>'FaturaCartaoId', '')::uuid  AS fatura_id,
                   NULLIF(j->>'PagadorId', '')::uuid       AS pagador_id,
                   NULLIF(j->>'GrupoPagadoresId', '')::uuid AS grupo_id,
                   (j->>'ValorLiquido')::numeric           AS valor,
                   (j->>'NumeroParcela')::int              AS parcela,
                   LEFT(j->>'DataVencimento', 10)::date    AS vencimento,
                   LOWER(BTRIM(COALESCE(j->>'Descricao', ''))) AS descricao,
                   (j->>'ChaveSerieImportacaoCartao') IS NOT NULL AS importada
            FROM ultimo
        ),
        classificadas AS (
            SELECT r.*,
                   CASE
                       WHEN r.cartao_id IS NULL THEN 'fora_do_cartao'
                       WHEN EXISTS (
                           SELECT 1 FROM contas_pagar c
                           WHERE c."CartaoId" = r.cartao_id AND c."DataVencimento" = r.vencimento
                             AND c."ValorLiquido" = r.valor AND c."NumeroParcela" = r.parcela
                             AND c."PagadorId" IS NOT DISTINCT FROM r.pagador_id
                             AND LOWER(BTRIM(c."Descricao")) = r.descricao) THEN 'gemea_identica'
                       WHEN EXISTS (
                           SELECT 1 FROM contas_pagar c
                           WHERE c."CartaoId" = r.cartao_id AND c."DataVencimento" = r.vencimento
                             AND c."ValorLiquido" = r.valor AND c."NumeroParcela" = r.parcela
                             AND c."PagadorId" IS NOT DISTINCT FROM r.pagador_id) THEN 'gemea_so_valor'
                       ELSE 'sem_gemea'
                   END AS classe
            FROM removidas r
        )
        SELECT classe, fatura_id, COUNT(*) AS qtd, SUM(valor) AS total,
               COUNT(*) FILTER (WHERE importada) AS importadas,
               COUNT(*) FILTER (WHERE grupo_id IS NOT NULL) AS com_grupo_pagadores,
               STRING_AGG(id::text || ':' || valor::text || ':' || COALESCE(vencimento::text, '') || ':p' || COALESCE(parcela::text, '') || ':' || REPLACE(REPLACE(LEFT(descricao, 40), ',', ' '), ':', ' '), ',' ORDER BY valor DESC) AS itens
        FROM classificadas
        GROUP BY classe, fatura_id
        ORDER BY classe, total DESC
        """;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (configuration.GetValue<bool>("Diagnostico:AuditoriaDedup"))
        {
            lifetime.ApplicationStarted.Register(() =>
                _ = Task.Run(() => ExecutarAsync(lifetime.ApplicationStopping), CancellationToken.None));
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task ExecutarAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Dá tempo às migrations de startup terminarem antes de ler.
            await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken);

            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var linhas = await LerAsync(db, cancellationToken);

            logger.LogWarning("DIAG-DEDUP inicio: {Grupos} grupo(s) classe/fatura", linhas.Count);
            foreach (var l in linhas)
            {
                logger.LogWarning(
                    "DIAG-DEDUP classe={Classe} fatura={Fatura} qtd={Qtd} total={Total} importadas={Importadas} comGrupo={ComGrupo} itens={Itens}",
                    l.Classe, l.FaturaId, l.Quantidade, l.Total, l.Importadas, l.ComGrupoPagadores, l.Itens);
            }

            logger.LogWarning("DIAG-DEDUP fim");
        }
        catch (OperationCanceledException)
        {
            // Aplicação encerrando.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "DIAG-DEDUP falhou");
        }
    }

    public static async Task<IReadOnlyList<LinhaDiagnostico>> LerAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var conexao = db.Database.GetDbConnection();
        if (conexao.State != ConnectionState.Open)
        {
            await conexao.OpenAsync(cancellationToken);
        }

        await using var comando = conexao.CreateCommand();
        comando.CommandText = Sql;
        comando.CommandTimeout = 120;

        var linhas = new List<LinhaDiagnostico>();
        await using var leitor = await comando.ExecuteReaderAsync(cancellationToken);
        while (await leitor.ReadAsync(cancellationToken))
        {
            linhas.Add(new LinhaDiagnostico(
                leitor.GetString(0),
                await leitor.IsDBNullAsync(1, cancellationToken) ? null : leitor.GetGuid(1),
                leitor.GetInt64(2),
                await leitor.IsDBNullAsync(3, cancellationToken) ? 0m : leitor.GetDecimal(3),
                leitor.GetInt64(4),
                leitor.GetInt64(5),
                leitor.GetString(6)));
        }

        return linhas;
    }

    public sealed record LinhaDiagnostico(
        string Classe,
        Guid? FaturaId,
        long Quantidade,
        decimal Total,
        long Importadas,
        long ComGrupoPagadores,
        string Itens);
}
