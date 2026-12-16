using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReembolsoRecorrente : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "GrupoReembolsoRecorrenteId",
                table: "regras_recorrencia",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReembolsoRecorrenteJson",
                table: "regras_recorrencia",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_regras_recorrencia_GrupoReembolsoRecorrenteId",
                table: "regras_recorrencia",
                column: "GrupoReembolsoRecorrenteId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_regras_recorrencia_GrupoReembolsoRecorrenteId",
                table: "regras_recorrencia");

            migrationBuilder.DropColumn(
                name: "GrupoReembolsoRecorrenteId",
                table: "regras_recorrencia");

            migrationBuilder.DropColumn(
                name: "ReembolsoRecorrenteJson",
                table: "regras_recorrencia");
        }
    }
}
