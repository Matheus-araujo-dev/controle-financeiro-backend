using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class IndicesContasPagarPorFamilia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_DataEmissao",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_DataVencimento",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_Descricao",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_StatusContaId_DataVencimento",
                table: "contas_pagar");

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_FamiliaId_DataEmissao",
                table: "contas_pagar",
                columns: new[] { "FamiliaId", "DataEmissao" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_FamiliaId_DataVencimento",
                table: "contas_pagar",
                columns: new[] { "FamiliaId", "DataVencimento" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_FamiliaId_StatusContaId_DataVencimento",
                table: "contas_pagar",
                columns: new[] { "FamiliaId", "StatusContaId", "DataVencimento" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_StatusContaId",
                table: "contas_pagar",
                column: "StatusContaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_FamiliaId_DataEmissao",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_FamiliaId_DataVencimento",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_FamiliaId_StatusContaId_DataVencimento",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_StatusContaId",
                table: "contas_pagar");

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_DataEmissao",
                table: "contas_pagar",
                column: "DataEmissao");

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_DataVencimento",
                table: "contas_pagar",
                column: "DataVencimento");

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_Descricao",
                table: "contas_pagar",
                column: "Descricao");

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_StatusContaId_DataVencimento",
                table: "contas_pagar",
                columns: new[] { "StatusContaId", "DataVencimento" });
        }
    }
}
