using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class FixDuplicateImportAndUniqueIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // INT-01/INT-46: esta migration já rodou nos bancos existentes; em banco novo ou
            // restaurado ela não apaga mais nada. A versão original excluía as duplicatas pela
            // chave de importação (e, sem tratar movimentações e compras planejadas, abortava o
            // boot quando a duplicata já estava paga). Agora a duplicata só recebe um sufixo na
            // chave, o suficiente para o índice único, e continua visível para revisão manual.
            // Limpeza de dados é script revisado, não migration de boot.
            migrationBuilder.Sql("""
                WITH ranked AS (
                    SELECT "Id",
                           ROW_NUMBER() OVER (
                               PARTITION BY "CartaoId", "ChaveSerieImportacaoCartao", "NumeroParcela", "QuantidadeParcelas", "DataVencimento"
                               ORDER BY "CreatedAtUtc" ASC, "Id" ASC
                           ) AS rn
                    FROM contas_pagar
                    WHERE "CartaoId" IS NOT NULL
                      AND "ChaveSerieImportacaoCartao" IS NOT NULL
                )
                UPDATE contas_pagar c
                SET "ChaveSerieImportacaoCartao" = LEFT(c."ChaveSerieImportacaoCartao", 180 - 47) || '|duplicata:' || c."Id"::text
                FROM ranked r
                WHERE r."Id" = c."Id" AND r.rn > 1;
                """);

            // Índice antigo, não único (IF EXISTS cobre o nome inteiro e o truncado pelo Postgres).
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS "IX_contas_pagar_CartaoId_ChaveSerieImportacaoCartao_NumeroParcela_QuantidadeParcelas";
                DROP INDEX IF EXISTS "IX_contas_pagar_CartaoId_ChaveSerieImportacaoCartao_NumeroParce";
                """);

            // Índice único com nome curto (o mesmo do modelo: HasDatabaseName), sem truncamento.
            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX IF NOT EXISTS "UX_contas_pagar_chave_importacao_cartao"
                ON contas_pagar ("CartaoId", "ChaveSerieImportacaoCartao", "NumeroParcela", "QuantidadeParcelas", "DataVencimento")
                WHERE "CartaoId" IS NOT NULL AND "ChaveSerieImportacaoCartao" IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS "UX_contas_pagar_chave_importacao_cartao";
                CREATE INDEX IF NOT EXISTS "IX_contas_pagar_CartaoId_ChaveSerieImportacaoCartao_NumeroParcela_QuantidadeParcelas"
                ON contas_pagar ("CartaoId", "ChaveSerieImportacaoCartao", "NumeroParcela", "QuantidadeParcelas")
                WHERE "CartaoId" IS NOT NULL AND "ChaveSerieImportacaoCartao" IS NOT NULL;
                """);
        }
    }
}
