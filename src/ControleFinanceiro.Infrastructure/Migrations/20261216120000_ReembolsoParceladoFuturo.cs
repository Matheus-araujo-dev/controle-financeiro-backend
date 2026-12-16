using ControleFinanceiro.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <summary>
    /// Só dados: parcelas de reembolso parcelado igual à compra (geradas, com mais de uma parcela) que
    /// nasceram Pendente vencendo em mês posterior ao atual passam a Futuro, como a recorrência; o
    /// TransicaoStatusFuturoService as devolve a Pendente quando o mês chega. Idempotente: só toca
    /// Pendente (nada liquidado, parcial ou cancelado) e fora de cartão.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261216120000_ReembolsoParceladoFuturo")]
    public partial class ReembolsoParceladoFuturo : Migration
    {
        private const string Pendente = "11111111-1111-1111-1111-111111111111";
        private const string Futuro = "77777777-7777-7777-7777-777777777777";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var tabela in new[] { "contas_receber", "contas_pagar" })
            {
                migrationBuilder.Sql($"""
                    UPDATE {tabela}
                       SET "StatusContaId" = '{Futuro}',
                           "UpdatedAtUtc" = now(),
                           "ConcurrencyStamp" = gen_random_uuid()
                     WHERE "StatusContaId" = '{Pendente}'
                       AND "GrupoReembolsoId" IS NOT NULL
                       AND "ContaVinculadaId" IS NOT NULL
                       AND "QuantidadeParcelas" > 1
                       AND "CartaoId" IS NULL
                       AND "DataVencimento" >= (date_trunc('month', CURRENT_DATE) + INTERVAL '1 month')::date;
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Futuro e Pendente são equivalentes em aberto; o job de transição já normaliza. Nada a desfazer.
        }
    }
}
