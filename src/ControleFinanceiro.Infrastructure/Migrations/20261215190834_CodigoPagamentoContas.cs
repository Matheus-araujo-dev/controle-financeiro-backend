using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CodigoPagamentoContas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CodigosPagamentoJson",
                table: "regras_recorrencia",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Padrao",
                table: "pessoas_chaves_pix",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CodigoPagamento",
                table: "contas_pagar",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TipoCodigoPagamento",
                table: "contas_pagar",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CodigosPagamentoJson",
                table: "regras_recorrencia");

            migrationBuilder.DropColumn(
                name: "Padrao",
                table: "pessoas_chaves_pix");

            migrationBuilder.DropColumn(
                name: "CodigoPagamento",
                table: "contas_pagar");

            migrationBuilder.DropColumn(
                name: "TipoCodigoPagamento",
                table: "contas_pagar");
        }
    }
}
