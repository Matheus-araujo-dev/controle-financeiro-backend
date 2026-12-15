using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AlertasConfiguraveis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Avisar",
                table: "regras_recorrencia",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "FusoHorario",
                table: "ConfiguracoesNotificacao",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "America/Sao_Paulo");

            migrationBuilder.AddColumn<string>(
                name: "HorariosEnvio",
                table: "ConfiguracoesNotificacao",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "07:00,18:00");

            migrationBuilder.CreateTable(
                name: "PreferenciasAlerta",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UsuarioId = table.Column<Guid>(type: "uuid", nullable: false),
                    Tipo = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Ativo = table.Column<bool>(type: "boolean", nullable: false),
                    Push = table.Column<bool>(type: "boolean", nullable: false),
                    Email = table.Column<bool>(type: "boolean", nullable: false),
                    Tela = table.Column<bool>(type: "boolean", nullable: false),
                    AntecedenciasDias = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: true),
                    UpdatedBy = table.Column<string>(type: "text", nullable: true),
                    FamiliaId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PreferenciasAlerta", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_preferencias_alerta_familia",
                table: "PreferenciasAlerta",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_preferencias_alerta_usuario_tipo",
                table: "PreferenciasAlerta",
                columns: new[] { "UsuarioId", "FamiliaId", "Tipo" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PreferenciasAlerta");

            migrationBuilder.DropColumn(
                name: "Avisar",
                table: "regras_recorrencia");

            migrationBuilder.DropColumn(
                name: "FusoHorario",
                table: "ConfiguracoesNotificacao");

            migrationBuilder.DropColumn(
                name: "HorariosEnvio",
                table: "ConfiguracoesNotificacao");
        }
    }
}
