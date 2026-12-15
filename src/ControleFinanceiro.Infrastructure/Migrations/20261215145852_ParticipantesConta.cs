using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ParticipantesConta : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "participantes_conta",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TipoLancamento = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ContaPagarId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContaReceberId = table.Column<Guid>(type: "uuid", nullable: true),
                    PessoaId = table.Column<Guid>(type: "uuid", nullable: false),
                    Valor = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Percentual = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    FamiliaId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_participantes_conta", x => x.Id);
                    table.ForeignKey(
                        name: "FK_participantes_conta_contas_pagar_ContaPagarId",
                        column: x => x.ContaPagarId,
                        principalTable: "contas_pagar",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_participantes_conta_contas_receber_ContaReceberId",
                        column: x => x.ContaReceberId,
                        principalTable: "contas_receber",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_participantes_conta_pessoas_PessoaId",
                        column: x => x.PessoaId,
                        principalTable: "pessoas",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_participantes_conta_ContaPagarId",
                table: "participantes_conta",
                column: "ContaPagarId");

            migrationBuilder.CreateIndex(
                name: "IX_participantes_conta_ContaReceberId",
                table: "participantes_conta",
                column: "ContaReceberId");

            migrationBuilder.CreateIndex(
                name: "IX_participantes_conta_FamiliaId",
                table: "participantes_conta",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_participantes_conta_PessoaId",
                table: "participantes_conta",
                column: "PessoaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "participantes_conta");
        }
    }
}
