using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PessoaStatusAvulsa : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ContasNaDispensaSugestao",
                table: "pessoas",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "pessoas",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Cadastrada");

            // Aditiva: pessoas existentes ficam Cadastrada; as inativas viram Arquivada (Ativo continua igual).
            migrationBuilder.Sql("UPDATE pessoas SET \"Status\" = 'Arquivada' WHERE \"Ativo\" = FALSE;");

            migrationBuilder.AddColumn<DateTime>(
                name: "SugestaoPromocaoDispensadaEmUtc",
                table: "pessoas",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_FamiliaId_Status",
                table: "pessoas",
                columns: new[] { "FamiliaId", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_pessoas_FamiliaId_Status",
                table: "pessoas");

            migrationBuilder.DropColumn(
                name: "ContasNaDispensaSugestao",
                table: "pessoas");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "pessoas");

            migrationBuilder.DropColumn(
                name: "SugestaoPromocaoDispensadaEmUtc",
                table: "pessoas");
        }
    }
}
