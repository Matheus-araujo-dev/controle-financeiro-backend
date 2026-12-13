using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddArquivosArmazenados : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "arquivos_armazenados",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FamiliaId = table.Column<Guid>(type: "uuid", nullable: false),
                    Categoria = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    NomeArquivo = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    TamanhoBytes = table.Column<long>(type: "bigint", nullable: false),
                    Conteudo = table.Column<byte[]>(type: "bytea", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_arquivos_armazenados", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_arquivos_armazenados_Categoria_CreatedAtUtc",
                table: "arquivos_armazenados",
                columns: new[] { "Categoria", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_arquivos_armazenados_FamiliaId",
                table: "arquivos_armazenados",
                column: "FamiliaId");

            // ARQ-02: PDFs e imagens já vêm comprimidos; sem compressão TOAST, substr() lê só o
            // bloco pedido (download em blocos de 1 MB) em vez de descomprimir o arquivo inteiro.
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql("ALTER TABLE arquivos_armazenados ALTER COLUMN \"Conteudo\" SET STORAGE EXTERNAL;");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "arquivos_armazenados");
        }
    }
}
