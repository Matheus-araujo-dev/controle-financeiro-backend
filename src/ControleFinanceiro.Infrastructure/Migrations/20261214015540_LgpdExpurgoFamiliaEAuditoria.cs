using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class LgpdExpurgoFamiliaEAuditoria : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DesativadaEmUtc",
                table: "familias",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FamiliaId",
                table: "audit_trail_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_audit_trail_entries_FamiliaId_OccurredAtUtc",
                table: "audit_trail_entries",
                columns: new[] { "FamiliaId", "OccurredAtUtc" });

            // Preenche a família das linhas de auditoria já existentes, para o expurgo por família
            // (LGPD) alcançar também o histórico. Só grava a coluna nova: nenhum dado é alterado ou
            // removido, e a linha sem família identificável continua com NULL.
            // 1) O JSON de criação/exclusão traz o FamiliaId do registro.
            migrationBuilder.Sql("""
                UPDATE audit_trail_entries
                SET "FamiliaId" = (substring(coalesce("AfterJson", "BeforeJson") from '"FamiliaId":"([0-9a-fA-F-]{36})"'))::uuid
                WHERE "FamiliaId" IS NULL
                  AND coalesce("AfterJson", "BeforeJson") ~ '"FamiliaId":"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}"'
                  AND substring(coalesce("AfterJson", "BeforeJson") from '"FamiliaId":"([0-9a-fA-F-]{36})"') <> '00000000-0000-0000-0000-000000000000';
                """);
            // 2) A própria família.
            migrationBuilder.Sql("""
                UPDATE audit_trail_entries SET "FamiliaId" = "EntityId"
                WHERE "FamiliaId" IS NULL AND "EntityName" = 'Familia';
                """);
            // 3) Alterações (o JSON só tem as colunas mudadas) herdam a família de outra linha do mesmo registro.
            migrationBuilder.Sql("""
                UPDATE audit_trail_entries a
                SET "FamiliaId" = origem."FamiliaId"
                FROM (
                    SELECT DISTINCT ON ("EntityName", "EntityId") "EntityName", "EntityId", "FamiliaId"
                    FROM audit_trail_entries
                    WHERE "FamiliaId" IS NOT NULL
                    ORDER BY "EntityName", "EntityId"
                ) origem
                WHERE a."FamiliaId" IS NULL
                  AND a."EntityName" = origem."EntityName"
                  AND a."EntityId" = origem."EntityId";
                """);
            // Família desativada antes desta versão: marca a data, para constar no expurgo.
            migrationBuilder.Sql("""
                UPDATE familias SET "DesativadaEmUtc" = now() WHERE NOT "Ativa" AND "DesativadaEmUtc" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_audit_trail_entries_FamiliaId_OccurredAtUtc",
                table: "audit_trail_entries");

            migrationBuilder.DropColumn(
                name: "DesativadaEmUtc",
                table: "familias");

            migrationBuilder.DropColumn(
                name: "FamiliaId",
                table: "audit_trail_entries");
        }
    }
}
