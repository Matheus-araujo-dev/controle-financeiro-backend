using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ContaBancariaResponsavel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ResponsavelPessoaId",
                table: "contas_bancarias",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_contas_bancarias_ResponsavelPessoaId",
                table: "contas_bancarias",
                column: "ResponsavelPessoaId");

            migrationBuilder.AddForeignKey(
                name: "FK_contas_bancarias_pessoas_ResponsavelPessoaId",
                table: "contas_bancarias",
                column: "ResponsavelPessoaId",
                principalTable: "pessoas",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_contas_bancarias_pessoas_ResponsavelPessoaId",
                table: "contas_bancarias");

            migrationBuilder.DropIndex(
                name: "IX_contas_bancarias_ResponsavelPessoaId",
                table: "contas_bancarias");

            migrationBuilder.DropColumn(
                name: "ResponsavelPessoaId",
                table: "contas_bancarias");
        }
    }
}
