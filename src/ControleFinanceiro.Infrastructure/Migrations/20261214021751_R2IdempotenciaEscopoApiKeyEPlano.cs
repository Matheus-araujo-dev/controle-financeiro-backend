using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class R2IdempotenciaEscopoApiKeyEPlano : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PlanoId",
                table: "contas_pagar",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HashCorpo",
                table: "chaves_idempotencia",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Escopo",
                table: "api_keys",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Legado");

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_PlanoId",
                table: "contas_pagar",
                column: "PlanoId",
                filter: "\"PlanoId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_contas_pagar_planos_PlanoId",
                table: "contas_pagar",
                column: "PlanoId",
                principalTable: "planos",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_contas_pagar_planos_PlanoId",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_PlanoId",
                table: "contas_pagar");

            migrationBuilder.DropColumn(
                name: "PlanoId",
                table: "contas_pagar");

            migrationBuilder.DropColumn(
                name: "HashCorpo",
                table: "chaves_idempotencia");

            migrationBuilder.DropColumn(
                name: "Escopo",
                table: "api_keys");
        }
    }
}
