using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RecorrenciaCompetenciaUnicaERemocaoDaFatura : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "CompetenciaRecorrencia",
                table: "contas_receber",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "CompetenciaRecorrencia",
                table: "contas_pagar",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RemovidaDaFatura",
                table: "contas_pagar",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Ocorrências já geradas pela regra recebem a competência (mês do vencimento). Se o
            // mesmo mês tiver mais de uma ocorrência (duplicata de gerações simultâneas), só a mais
            // antiga é marcada: as demais ficam sem competência — nenhum lançamento é apagado.
            foreach (var tabela in new[] { "contas_pagar", "contas_receber" })
            {
                migrationBuilder.Sql($"""
                    UPDATE {tabela} AS c
                    SET "CompetenciaRecorrencia" = o.competencia
                    FROM (
                        SELECT "Id",
                               date_trunc('month', "DataVencimento")::date AS competencia,
                               ROW_NUMBER() OVER (
                                   PARTITION BY "RegraRecorrenciaId", date_trunc('month', "DataVencimento")
                                   ORDER BY "CreatedAtUtc", "Id") AS ordem
                        FROM {tabela}
                        WHERE "Origem" = 'Recorrencia' AND "RegraRecorrenciaId" IS NOT NULL
                    ) AS o
                    WHERE c."Id" = o."Id" AND o.ordem = 1;
                    """);
            }

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_RegraRecorrenciaId_CompetenciaRecorrencia",
                table: "contas_receber",
                columns: new[] { "RegraRecorrenciaId", "CompetenciaRecorrencia" },
                unique: true,
                filter: "\"CompetenciaRecorrencia\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_RegraRecorrenciaId_CompetenciaRecorrencia",
                table: "contas_pagar",
                columns: new[] { "RegraRecorrenciaId", "CompetenciaRecorrencia" },
                unique: true,
                filter: "\"CompetenciaRecorrencia\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_contas_receber_RegraRecorrenciaId_CompetenciaRecorrencia",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_RegraRecorrenciaId_CompetenciaRecorrencia",
                table: "contas_pagar");

            migrationBuilder.DropColumn(
                name: "CompetenciaRecorrencia",
                table: "contas_receber");

            migrationBuilder.DropColumn(
                name: "CompetenciaRecorrencia",
                table: "contas_pagar");

            migrationBuilder.DropColumn(
                name: "RemovidaDaFatura",
                table: "contas_pagar");
        }
    }
}
