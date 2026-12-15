using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class LixeiraEDesfazer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_pessoas_FamiliaId_CpfCnpj",
                table: "pessoas");

            migrationBuilder.DropIndex(
                name: "IX_memorias_estabelecimento_FamiliaId_CartaoId_Chave",
                table: "memorias_estabelecimento");

            migrationBuilder.DropIndex(
                name: "UX_contas_pagar_chave_importacao_cartao",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "IX_contas_gerenciais_FamiliaId",
                table: "contas_gerenciais");

            migrationBuilder.DropIndex(
                name: "IX_contas_gerenciais_FamiliaId_Codigo",
                table: "contas_gerenciais");

            migrationBuilder.AddColumn<DateTime>(
                name: "ExcluidoEmUtc",
                table: "regras_recorrencia",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExclusaoId",
                table: "regras_recorrencia",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExcluidoEmUtc",
                table: "pessoas",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExclusaoId",
                table: "pessoas",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExcluidoEmUtc",
                table: "memorias_estabelecimento",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExclusaoId",
                table: "memorias_estabelecimento",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExcluidoEmUtc",
                table: "contas_receber",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExclusaoId",
                table: "contas_receber",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExcluidoEmUtc",
                table: "contas_pagar",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExclusaoId",
                table: "contas_pagar",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExcluidoEmUtc",
                table: "contas_gerenciais",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExclusaoId",
                table: "contas_gerenciais",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "registros_desfazer",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OperacaoId = table.Column<Guid>(type: "uuid", nullable: false),
                    FamiliaId = table.Column<Guid>(type: "uuid", nullable: true),
                    Ordem = table.Column<long>(type: "bigint", nullable: false),
                    Entidade = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    EntidadeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Acao = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AntesJson = table.Column<string>(type: "text", nullable: true),
                    DepoisJson = table.Column<string>(type: "text", nullable: true),
                    OcorridoEmUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DesfeitoEmUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_registros_desfazer", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_regras_recorrencia_FamiliaId_ExcluidoEmUtc",
                table: "regras_recorrencia",
                columns: new[] { "FamiliaId", "ExcluidoEmUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_FamiliaId_CpfCnpj",
                table: "pessoas",
                columns: new[] { "FamiliaId", "CpfCnpj" },
                unique: true,
                filter: "\"CpfCnpj\" IS NOT NULL AND \"ExcluidoEmUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_FamiliaId_ExcluidoEmUtc",
                table: "pessoas",
                columns: new[] { "FamiliaId", "ExcluidoEmUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_memorias_estabelecimento_FamiliaId_CartaoId_Chave",
                table: "memorias_estabelecimento",
                columns: new[] { "FamiliaId", "CartaoId", "Chave" },
                unique: true,
                filter: "\"ExcluidoEmUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_memorias_estabelecimento_FamiliaId_ExcluidoEmUtc",
                table: "memorias_estabelecimento",
                columns: new[] { "FamiliaId", "ExcluidoEmUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_FamiliaId_ExcluidoEmUtc",
                table: "contas_receber",
                columns: new[] { "FamiliaId", "ExcluidoEmUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_FamiliaId_ExcluidoEmUtc",
                table: "contas_pagar",
                columns: new[] { "FamiliaId", "ExcluidoEmUtc" });

            migrationBuilder.CreateIndex(
                name: "UX_contas_pagar_chave_importacao_cartao",
                table: "contas_pagar",
                columns: new[] { "CartaoId", "ChaveSerieImportacaoCartao", "NumeroParcela", "QuantidadeParcelas", "DataVencimento" },
                unique: true,
                filter: "\"CartaoId\" IS NOT NULL AND \"ChaveSerieImportacaoCartao\" IS NOT NULL AND \"ExcluidoEmUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_contas_gerenciais_FamiliaId_Codigo",
                table: "contas_gerenciais",
                columns: new[] { "FamiliaId", "Codigo" },
                unique: true,
                filter: "\"Codigo\" IS NOT NULL AND \"ExcluidoEmUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_contas_gerenciais_FamiliaId_ExcluidoEmUtc",
                table: "contas_gerenciais",
                columns: new[] { "FamiliaId", "ExcluidoEmUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_registros_desfazer_OcorridoEmUtc",
                table: "registros_desfazer",
                column: "OcorridoEmUtc");

            migrationBuilder.CreateIndex(
                name: "IX_registros_desfazer_OperacaoId_Ordem",
                table: "registros_desfazer",
                columns: new[] { "OperacaoId", "Ordem" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "registros_desfazer");

            migrationBuilder.DropIndex(
                name: "IX_regras_recorrencia_FamiliaId_ExcluidoEmUtc",
                table: "regras_recorrencia");

            migrationBuilder.DropIndex(
                name: "IX_pessoas_FamiliaId_CpfCnpj",
                table: "pessoas");

            migrationBuilder.DropIndex(
                name: "IX_pessoas_FamiliaId_ExcluidoEmUtc",
                table: "pessoas");

            migrationBuilder.DropIndex(
                name: "IX_memorias_estabelecimento_FamiliaId_CartaoId_Chave",
                table: "memorias_estabelecimento");

            migrationBuilder.DropIndex(
                name: "IX_memorias_estabelecimento_FamiliaId_ExcluidoEmUtc",
                table: "memorias_estabelecimento");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_FamiliaId_ExcluidoEmUtc",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_FamiliaId_ExcluidoEmUtc",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "UX_contas_pagar_chave_importacao_cartao",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "IX_contas_gerenciais_FamiliaId_Codigo",
                table: "contas_gerenciais");

            migrationBuilder.DropIndex(
                name: "IX_contas_gerenciais_FamiliaId_ExcluidoEmUtc",
                table: "contas_gerenciais");

            migrationBuilder.DropColumn(
                name: "ExcluidoEmUtc",
                table: "regras_recorrencia");

            migrationBuilder.DropColumn(
                name: "ExclusaoId",
                table: "regras_recorrencia");

            migrationBuilder.DropColumn(
                name: "ExcluidoEmUtc",
                table: "pessoas");

            migrationBuilder.DropColumn(
                name: "ExclusaoId",
                table: "pessoas");

            migrationBuilder.DropColumn(
                name: "ExcluidoEmUtc",
                table: "memorias_estabelecimento");

            migrationBuilder.DropColumn(
                name: "ExclusaoId",
                table: "memorias_estabelecimento");

            migrationBuilder.DropColumn(
                name: "ExcluidoEmUtc",
                table: "contas_receber");

            migrationBuilder.DropColumn(
                name: "ExclusaoId",
                table: "contas_receber");

            migrationBuilder.DropColumn(
                name: "ExcluidoEmUtc",
                table: "contas_pagar");

            migrationBuilder.DropColumn(
                name: "ExclusaoId",
                table: "contas_pagar");

            migrationBuilder.DropColumn(
                name: "ExcluidoEmUtc",
                table: "contas_gerenciais");

            migrationBuilder.DropColumn(
                name: "ExclusaoId",
                table: "contas_gerenciais");

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_FamiliaId_CpfCnpj",
                table: "pessoas",
                columns: new[] { "FamiliaId", "CpfCnpj" },
                unique: true,
                filter: "\"CpfCnpj\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_memorias_estabelecimento_FamiliaId_CartaoId_Chave",
                table: "memorias_estabelecimento",
                columns: new[] { "FamiliaId", "CartaoId", "Chave" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_contas_pagar_chave_importacao_cartao",
                table: "contas_pagar",
                columns: new[] { "CartaoId", "ChaveSerieImportacaoCartao", "NumeroParcela", "QuantidadeParcelas", "DataVencimento" },
                unique: true,
                filter: "\"CartaoId\" IS NOT NULL AND \"ChaveSerieImportacaoCartao\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_contas_gerenciais_FamiliaId",
                table: "contas_gerenciais",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_contas_gerenciais_FamiliaId_Codigo",
                table: "contas_gerenciais",
                columns: new[] { "FamiliaId", "Codigo" },
                unique: true,
                filter: "\"Codigo\" IS NOT NULL");
        }
    }
}
