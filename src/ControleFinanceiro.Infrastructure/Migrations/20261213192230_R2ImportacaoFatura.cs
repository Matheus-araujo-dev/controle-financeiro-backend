using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class R2ImportacaoFatura : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SugestaoJson",
                table: "itens_conciliacao",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DiferencaLeitura",
                table: "conciliacoes",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LeituraParcial",
                table: "conciliacoes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LeituraParcialAceitaEmUtc",
                table: "conciliacoes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PagadorPadraoId",
                table: "cartoes",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "importacoes_fatura",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NomeArquivo = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    Formato = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    ChaveArquivo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    HashArquivo = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TamanhoBytes = table.Column<long>(type: "bigint", nullable: false),
                    CartaoIdInformado = table.Column<Guid>(type: "uuid", nullable: true),
                    FaturaIdInformada = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Etapa = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Tentativas = table.Column<int>(type: "integer", nullable: false),
                    ProcessandoDesdeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ErroCodigo = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    ErroMensagem = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ResultadoJson = table.Column<string>(type: "text", nullable: true),
                    FaturaId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConciliacaoId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    FamiliaId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_importacoes_fatura", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_cartoes_PagadorPadraoId",
                table: "cartoes",
                column: "PagadorPadraoId");

            migrationBuilder.CreateIndex(
                name: "IX_importacoes_fatura_FamiliaId",
                table: "importacoes_fatura",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_importacoes_fatura_FamiliaId_HashArquivo",
                table: "importacoes_fatura",
                columns: new[] { "FamiliaId", "HashArquivo" });

            migrationBuilder.CreateIndex(
                name: "IX_importacoes_fatura_Status_CreatedAtUtc",
                table: "importacoes_fatura",
                columns: new[] { "Status", "CreatedAtUtc" });

            migrationBuilder.AddForeignKey(
                name: "FK_cartoes_pessoas_PagadorPadraoId",
                table: "cartoes",
                column: "PagadorPadraoId",
                principalTable: "pessoas",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // R2-IMP-01: as sugestões automáticas antigas foram gravadas no rascunho do item, num formato
            // que a tela descartava. Passam para a coluna própria e o rascunho fica livre. Só toca nos
            // rascunhos gerados pelo servidor (marcados com "fonteIA":true); se algum não for JSON válido,
            // nada é movido e a migração segue.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    UPDATE itens_conciliacao
                    SET "SugestaoJson" = ((("RascunhoJson")::jsonb - 'fonteIA')
                            || jsonb_build_object('itemId', "Id", 'origem', 'ia'))::text,
                        "RascunhoJson" = NULL
                    WHERE "RascunhoJson" LIKE '%"fonteIA":true%'
                      AND "SugestaoJson" IS NULL;
                EXCEPTION WHEN others THEN
                    RAISE NOTICE 'Sugestoes antigas nao migradas: %', SQLERRM;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_cartoes_pessoas_PagadorPadraoId",
                table: "cartoes");

            migrationBuilder.DropTable(
                name: "importacoes_fatura");

            migrationBuilder.DropIndex(
                name: "IX_cartoes_PagadorPadraoId",
                table: "cartoes");

            migrationBuilder.DropColumn(
                name: "SugestaoJson",
                table: "itens_conciliacao");

            migrationBuilder.DropColumn(
                name: "DiferencaLeitura",
                table: "conciliacoes");

            migrationBuilder.DropColumn(
                name: "LeituraParcial",
                table: "conciliacoes");

            migrationBuilder.DropColumn(
                name: "LeituraParcialAceitaEmUtc",
                table: "conciliacoes");

            migrationBuilder.DropColumn(
                name: "PagadorPadraoId",
                table: "cartoes");
        }
    }
}
