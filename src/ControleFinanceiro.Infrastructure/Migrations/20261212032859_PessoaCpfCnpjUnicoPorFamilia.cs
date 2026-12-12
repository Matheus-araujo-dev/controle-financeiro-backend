using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PessoaCpfCnpjUnicoPorFamilia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_pessoas_CpfCnpj",
                table: "pessoas");

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_FamiliaId_CpfCnpj",
                table: "pessoas",
                columns: new[] { "FamiliaId", "CpfCnpj" },
                unique: true,
                filter: "\"CpfCnpj\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_pessoas_FamiliaId_CpfCnpj",
                table: "pessoas");

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_CpfCnpj",
                table: "pessoas",
                column: "CpfCnpj",
                unique: true,
                filter: "\"CpfCnpj\" IS NOT NULL");
        }
    }
}
