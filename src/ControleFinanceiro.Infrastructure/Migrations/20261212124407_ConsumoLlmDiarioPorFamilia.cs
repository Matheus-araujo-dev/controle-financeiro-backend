using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ConsumoLlmDiarioPorFamilia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "consumos_llm_diarios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Data = table.Column<DateOnly>(type: "date", nullable: false),
                    TokensEntrada = table.Column<long>(type: "bigint", nullable: false),
                    TokensSaida = table.Column<long>(type: "bigint", nullable: false),
                    Chamadas = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    FamiliaId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_consumos_llm_diarios", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_consumos_llm_diarios_familia_data",
                table: "consumos_llm_diarios",
                columns: new[] { "FamiliaId", "Data" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_consumos_llm_diarios_FamiliaId",
                table: "consumos_llm_diarios",
                column: "FamiliaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "consumos_llm_diarios");
        }
    }
}
