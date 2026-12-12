using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WhatsappUsuarioVerificacaoETelefoneUnico : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CodigoEnviadoEm",
                table: "whatsapp_usuarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CodigoExpiraEm",
                table: "whatsapp_usuarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CodigoVerificacaoHash",
                table: "whatsapp_usuarios",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TentativasCodigo",
                table: "whatsapp_usuarios",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Número ativo em mais de uma conta: não há como saber qual cadastro é o do
            // dono (nenhum foi verificado). Todos voltam a inativo e cada um confirma de
            // novo pelo código. Sem isto o índice único abaixo falharia com esses dados.
            migrationBuilder.Sql("""
                UPDATE whatsapp_usuarios
                SET "Ativo" = FALSE
                WHERE "Ativo"
                  AND "Telefone" IN (
                      SELECT "Telefone"
                      FROM whatsapp_usuarios
                      WHERE "Ativo"
                      GROUP BY "Telefone"
                      HAVING COUNT(*) > 1);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_whatsapp_usuarios_Telefone_ativo",
                table: "whatsapp_usuarios",
                column: "Telefone",
                unique: true,
                filter: "\"Ativo\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_whatsapp_usuarios_Telefone_ativo",
                table: "whatsapp_usuarios");

            migrationBuilder.DropColumn(
                name: "CodigoEnviadoEm",
                table: "whatsapp_usuarios");

            migrationBuilder.DropColumn(
                name: "CodigoExpiraEm",
                table: "whatsapp_usuarios");

            migrationBuilder.DropColumn(
                name: "CodigoVerificacaoHash",
                table: "whatsapp_usuarios");

            migrationBuilder.DropColumn(
                name: "TentativasCodigo",
                table: "whatsapp_usuarios");
        }
    }
}
