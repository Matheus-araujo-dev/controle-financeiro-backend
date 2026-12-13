using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AgenteVinculoTurnoEConsumoPorMensagem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "MensagemId",
                table: "ai_tool_calls",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TokensEntrada",
                table: "ai_mensagens",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TokensSaida",
                table: "ai_mensagens",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_ai_tool_calls_MensagemId",
                table: "ai_tool_calls",
                column: "MensagemId");

            migrationBuilder.AddForeignKey(
                name: "FK_ai_tool_calls_ai_mensagens_MensagemId",
                table: "ai_tool_calls",
                column: "MensagemId",
                principalTable: "ai_mensagens",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ai_tool_calls_ai_mensagens_MensagemId",
                table: "ai_tool_calls");

            migrationBuilder.DropIndex(
                name: "IX_ai_tool_calls_MensagemId",
                table: "ai_tool_calls");

            migrationBuilder.DropColumn(
                name: "MensagemId",
                table: "ai_tool_calls");

            migrationBuilder.DropColumn(
                name: "TokensEntrada",
                table: "ai_mensagens");

            migrationBuilder.DropColumn(
                name: "TokensSaida",
                table: "ai_mensagens");
        }
    }
}
