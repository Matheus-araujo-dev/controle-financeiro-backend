using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddConfiguracaoLlm : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "configuracoes_llm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    BaseUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FastModel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ReasoningModel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    MaxTokens = table.Column<int>(type: "integer", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    ChaveProtegida = table.Column<string>(type: "text", nullable: true),
                    ChaveUltimos4 = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    FamiliaId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_configuracoes_llm", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "muse_llm_solicitacoes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestJson = table.Column<string>(type: "text", nullable: false),
                    ResponseJson = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CriadaEm = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RespondidaEm = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExpiraEm = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    FamiliaId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_muse_llm_solicitacoes", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_configuracoes_llm_FamiliaId",
                table: "configuracoes_llm",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_configuracoes_llm_familia_unique",
                table: "configuracoes_llm",
                column: "FamiliaId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_muse_llm_solicitacoes_ExpiraEm",
                table: "muse_llm_solicitacoes",
                column: "ExpiraEm");

            migrationBuilder.CreateIndex(
                name: "IX_muse_llm_solicitacoes_FamiliaId",
                table: "muse_llm_solicitacoes",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_muse_llm_solicitacoes_status",
                table: "muse_llm_solicitacoes",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "muse_llm_solicitacoes");

            migrationBuilder.DropTable(
                name: "configuracoes_llm");
        }
    }
}
