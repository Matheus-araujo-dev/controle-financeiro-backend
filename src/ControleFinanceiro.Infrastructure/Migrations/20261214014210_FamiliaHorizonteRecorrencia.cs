using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class FamiliaHorizonteRecorrencia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "GerarTodasOcorrenciasRecorrencia",
                table: "familias",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "HorizonteRecorrenciaMeses",
                table: "familias",
                type: "integer",
                nullable: false,
                defaultValue: 6);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GerarTodasOcorrenciasRecorrencia",
                table: "familias");

            migrationBuilder.DropColumn(
                name: "HorizonteRecorrenciaMeses",
                table: "familias");
        }
    }
}
