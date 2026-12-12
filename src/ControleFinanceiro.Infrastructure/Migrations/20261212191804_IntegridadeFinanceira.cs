using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class IntegridadeFinanceira : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // INT-46: o índice único foi criado por SQL com um nome de 86 caracteres, que o Postgres
            // truncou para 63 de forma diferente do nome calculado pelo EF. Remove qualquer das duas
            // formas e cria o índice com o nome curto do modelo (já existe em banco novo).
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS "IX_contas_pagar_CartaoId_ChaveSerieImportacaoCartao_NumeroParc~";
                DROP INDEX IF EXISTS "IX_contas_pagar_CartaoId_ChaveSerieImportacaoCartao_NumeroParce";
                CREATE UNIQUE INDEX IF NOT EXISTS "UX_contas_pagar_chave_importacao_cartao"
                ON contas_pagar ("CartaoId", "ChaveSerieImportacaoCartao", "NumeroParcela", "QuantidadeParcelas", "DataVencimento")
                WHERE "CartaoId" IS NOT NULL AND "ChaveSerieImportacaoCartao" IS NOT NULL;
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "ConcurrencyStamp",
                table: "planos",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<decimal>(
                name: "TotalAportado",
                table: "planos",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            // INT-24: o saldo aportado passa a ser guardado; até aqui ele era ValorMensal * ParcelasPagas.
            // INT-34: cada plano começa com um carimbo de concorrência próprio.
            migrationBuilder.Sql("""
                UPDATE planos SET "TotalAportado" = "ValorMensal" * "ParcelasPagas", "ConcurrencyStamp" = gen_random_uuid();
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "ContaPagarAproveitadaId",
                table: "itens_importados_whatsapp",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "chaves_idempotencia",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Operacao = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Chave = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    RecursoId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    FamiliaId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chaves_idempotencia", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "whatsapp_mensagens_recebidas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalMessageId = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    FamiliaId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_whatsapp_mensagens_recebidas", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_itens_importados_whatsapp_ContaPagarAproveitadaId",
                table: "itens_importados_whatsapp",
                column: "ContaPagarAproveitadaId");

            migrationBuilder.CreateIndex(
                name: "IX_chaves_idempotencia_FamiliaId",
                table: "chaves_idempotencia",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_chaves_idempotencia_FamiliaId_Operacao_Chave",
                table: "chaves_idempotencia",
                columns: new[] { "FamiliaId", "Operacao", "Chave" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_whatsapp_mensagens_recebidas_ExternalMessageId",
                table: "whatsapp_mensagens_recebidas",
                column: "ExternalMessageId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_whatsapp_mensagens_recebidas_FamiliaId",
                table: "whatsapp_mensagens_recebidas",
                column: "FamiliaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "chaves_idempotencia");

            migrationBuilder.DropTable(
                name: "whatsapp_mensagens_recebidas");

            migrationBuilder.DropIndex(
                name: "IX_itens_importados_whatsapp_ContaPagarAproveitadaId",
                table: "itens_importados_whatsapp");

            migrationBuilder.DropColumn(
                name: "ConcurrencyStamp",
                table: "planos");

            migrationBuilder.DropColumn(
                name: "TotalAportado",
                table: "planos");

            migrationBuilder.DropColumn(
                name: "ContaPagarAproveitadaId",
                table: "itens_importados_whatsapp");

            migrationBuilder.Sql("""
                ALTER INDEX IF EXISTS "UX_contas_pagar_chave_importacao_cartao"
                RENAME TO "IX_contas_pagar_CartaoId_ChaveSerieImportacaoCartao_NumeroParc~";
                """);
        }
    }
}
