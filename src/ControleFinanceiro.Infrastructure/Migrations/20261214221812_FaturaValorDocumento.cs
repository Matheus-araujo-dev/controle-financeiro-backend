using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class FaturaValorDocumento : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ValorConferido",
                table: "faturas_cartao",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ValorDocumento",
                table: "faturas_cartao",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            if (migrationBuilder.ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                return;
            }

            // Até aqui o valor da fatura era a soma dos itens: ela passa a ser o "conferido".
            migrationBuilder.Sql("""UPDATE faturas_cartao SET "ValorConferido" = "ValorTotal";""");

            // Backfill: importações já processadas passam a valer pelo total do documento da revisão mais
            // recente da fatura (como o fluxo novo faz ao processar). Fatura paga não muda.
            migrationBuilder.Sql("""
                UPDATE faturas_cartao f
                SET "ValorDocumento" = d."TotalDocumento",
                    "ValorTotal" = d."TotalDocumento",
                    "ConcurrencyStamp" = gen_random_uuid(),
                    "UpdatedAtUtc" = now() at time zone 'utc'
                FROM (
                    SELECT DISTINCT ON (c."FaturaId") c."FaturaId", c."TotalDocumento"
                    FROM conciliacoes c
                    WHERE c."FaturaId" IS NOT NULL AND c."TotalDocumento" IS NOT NULL AND c."Status" <> 'Cancelada'
                    ORDER BY c."FaturaId", c."CreatedAtUtc" DESC
                ) d
                WHERE f."Id" = d."FaturaId" AND f."Status" <> 'Paga';
                """);

            // A conta a pagar consolidada da fatura fechada, ainda não paga, acompanha o novo valor
            // (mesma regra de FaturaCartaoSincronizador: só valores positivos).
            migrationBuilder.Sql("""
                UPDATE contas_pagar cp
                SET "ValorOriginal" = f."ValorTotal",
                    "ValorDesconto" = 0, "ValorJuros" = 0, "ValorMulta" = 0,
                    "ValorLiquido" = f."ValorTotal",
                    "ConcurrencyStamp" = gen_random_uuid(),
                    "UpdatedAtUtc" = now() at time zone 'utc'
                FROM faturas_cartao f
                WHERE cp."FaturaCartaoId" = f."Id" AND cp."CartaoId" IS NULL
                  AND f."ValorDocumento" IS NOT NULL AND f."Status" = 'Fechada' AND f."ValorTotal" > 0
                  AND cp."ValorLiquido" <> f."ValorTotal"
                  AND cp."StatusContaId" NOT IN ('22222222-2222-2222-2222-222222222222',
                                                 '44444444-4444-4444-4444-444444444444',
                                                 '55555555-5555-5555-5555-555555555555');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Aditiva: não executar em produção (o valor das faturas voltaria a ser só a soma dos itens).
            migrationBuilder.DropColumn(
                name: "ValorConferido",
                table: "faturas_cartao");

            migrationBuilder.DropColumn(
                name: "ValorDocumento",
                table: "faturas_cartao");
        }
    }
}
