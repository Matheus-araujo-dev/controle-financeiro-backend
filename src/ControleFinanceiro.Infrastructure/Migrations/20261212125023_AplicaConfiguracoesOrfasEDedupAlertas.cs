using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AplicaConfiguracoesOrfasEDedupAlertas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AnexoVinculos_AnexoId",
                table: "AnexoVinculos");

            migrationBuilder.RenameIndex(
                name: "IX_PushSubscriptions_FamiliaId",
                table: "PushSubscriptions",
                newName: "IX_push_subscriptions_familia");

            migrationBuilder.RenameIndex(
                name: "IX_ConfiguracoesNotificacao_FamiliaId",
                table: "ConfiguracoesNotificacao",
                newName: "IX_configuracoes_notificacao_familia");

            migrationBuilder.AlterColumn<string>(
                name: "P256dh",
                table: "PushSubscriptions",
                type: "character varying(512)",
                maxLength: 512,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "Endpoint",
                table: "PushSubscriptions",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "Auth",
                table: "PushSubscriptions",
                type: "character varying(256)",
                maxLength: 256,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "EmailDestinatario",
                table: "ConfiguracoesNotificacao",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "NomeArquivoOriginal",
                table: "Anexos",
                type: "character varying(255)",
                maxLength: 255,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "MimeType",
                table: "Anexos",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "HashSha256",
                table: "Anexos",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "CaminhoArquivo",
                table: "Anexos",
                type: "character varying(500)",
                maxLength: 500,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "TipoAlerta",
                table: "AlertasWhatsappEnviados",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "Telefone",
                table: "AlertasWhatsappEnviados",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "ChaveReferencia",
                table: "AlertasWhatsappEnviados",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "TipoAlerta",
                table: "AlertasDigitaisEnviados",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "ChaveReferencia",
                table: "AlertasDigitaisEnviados",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "Canal",
                table: "AlertasDigitaisEnviados",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            // Os índices únicos abaixo nunca existiram (INT-21): remove as duplicatas que a falta
            // deles permitiu, mantendo um registro por chave. Só registros técnicos (log de alerta
            // enviado, inscrição de push, preferência de notificação, vínculo de anexo repetido).
            migrationBuilder.Sql("""
                DELETE FROM "AlertasDigitaisEnviados" a
                USING "AlertasDigitaisEnviados" b
                WHERE a."UsuarioId" = b."UsuarioId" AND a."Canal" = b."Canal" AND a."TipoAlerta" = b."TipoAlerta"
                  AND a."ChaveReferencia" = b."ChaveReferencia" AND a."DataEnvio" = b."DataEnvio" AND a."Id" > b."Id";

                DELETE FROM "AlertasWhatsappEnviados" a
                USING "AlertasWhatsappEnviados" b
                WHERE a."Telefone" = b."Telefone" AND a."TipoAlerta" = b."TipoAlerta"
                  AND a."ChaveReferencia" = b."ChaveReferencia" AND a."DataEnvio" = b."DataEnvio" AND a."Id" > b."Id";

                DELETE FROM "ConfiguracoesNotificacao" a
                USING "ConfiguracoesNotificacao" b
                WHERE a."UsuarioId" = b."UsuarioId"
                  AND (a."UpdatedAtUtc" < b."UpdatedAtUtc" OR (a."UpdatedAtUtc" = b."UpdatedAtUtc" AND a."Id" > b."Id"));

                DELETE FROM "PushSubscriptions" a
                USING "PushSubscriptions" b
                WHERE a."UsuarioId" = b."UsuarioId" AND a."Endpoint" = b."Endpoint"
                  AND (a."UpdatedAtUtc" < b."UpdatedAtUtc" OR (a."UpdatedAtUtc" = b."UpdatedAtUtc" AND a."Id" > b."Id"));

                DELETE FROM "AnexoVinculos" a
                USING "AnexoVinculos" b
                WHERE a."AnexoId" = b."AnexoId" AND a."TipoEntidade" = b."TipoEntidade"
                  AND a."EntidadeId" = b."EntidadeId" AND a."Id" > b."Id";
                """);

            migrationBuilder.CreateTable(
                name: "DataProtectionKeys",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    FriendlyName = table.Column<string>(type: "text", nullable: true),
                    Xml = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataProtectionKeys", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_push_subscriptions_usuario_endpoint",
                table: "PushSubscriptions",
                columns: new[] { "UsuarioId", "Endpoint" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_configuracoes_notificacao_usuario",
                table: "ConfiguracoesNotificacao",
                column: "UsuarioId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AnexoVinculos_AnexoId_TipoEntidade_EntidadeId",
                table: "AnexoVinculos",
                columns: new[] { "AnexoId", "TipoEntidade", "EntidadeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AnexoVinculos_TipoEntidade_EntidadeId",
                table: "AnexoVinculos",
                columns: new[] { "TipoEntidade", "EntidadeId" });

            migrationBuilder.CreateIndex(
                name: "IX_Anexos_ConversaAiId",
                table: "Anexos",
                column: "ConversaAiId");

            migrationBuilder.CreateIndex(
                name: "IX_Anexos_HashSha256",
                table: "Anexos",
                column: "HashSha256");

            migrationBuilder.CreateIndex(
                name: "IX_Anexos_ImportacaoWhatsappId",
                table: "Anexos",
                column: "ImportacaoWhatsappId");

            migrationBuilder.CreateIndex(
                name: "IX_whatsapp_alertas_enviados_dedup",
                table: "AlertasWhatsappEnviados",
                columns: new[] { "Telefone", "TipoAlerta", "ChaveReferencia", "DataEnvio" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_alertas_digitais_enviados_dedup",
                table: "AlertasDigitaisEnviados",
                columns: new[] { "UsuarioId", "Canal", "TipoAlerta", "ChaveReferencia", "DataEnvio" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DataProtectionKeys");

            migrationBuilder.DropIndex(
                name: "IX_push_subscriptions_usuario_endpoint",
                table: "PushSubscriptions");

            migrationBuilder.DropIndex(
                name: "IX_configuracoes_notificacao_usuario",
                table: "ConfiguracoesNotificacao");

            migrationBuilder.DropIndex(
                name: "IX_AnexoVinculos_AnexoId_TipoEntidade_EntidadeId",
                table: "AnexoVinculos");

            migrationBuilder.DropIndex(
                name: "IX_AnexoVinculos_TipoEntidade_EntidadeId",
                table: "AnexoVinculos");

            migrationBuilder.DropIndex(
                name: "IX_Anexos_ConversaAiId",
                table: "Anexos");

            migrationBuilder.DropIndex(
                name: "IX_Anexos_HashSha256",
                table: "Anexos");

            migrationBuilder.DropIndex(
                name: "IX_Anexos_ImportacaoWhatsappId",
                table: "Anexos");

            migrationBuilder.DropIndex(
                name: "IX_whatsapp_alertas_enviados_dedup",
                table: "AlertasWhatsappEnviados");

            migrationBuilder.DropIndex(
                name: "IX_alertas_digitais_enviados_dedup",
                table: "AlertasDigitaisEnviados");

            migrationBuilder.RenameIndex(
                name: "IX_push_subscriptions_familia",
                table: "PushSubscriptions",
                newName: "IX_PushSubscriptions_FamiliaId");

            migrationBuilder.RenameIndex(
                name: "IX_configuracoes_notificacao_familia",
                table: "ConfiguracoesNotificacao",
                newName: "IX_ConfiguracoesNotificacao_FamiliaId");

            migrationBuilder.AlterColumn<string>(
                name: "P256dh",
                table: "PushSubscriptions",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(512)",
                oldMaxLength: 512);

            migrationBuilder.AlterColumn<string>(
                name: "Endpoint",
                table: "PushSubscriptions",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(2048)",
                oldMaxLength: 2048);

            migrationBuilder.AlterColumn<string>(
                name: "Auth",
                table: "PushSubscriptions",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(256)",
                oldMaxLength: 256);

            migrationBuilder.AlterColumn<string>(
                name: "EmailDestinatario",
                table: "ConfiguracoesNotificacao",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "NomeArquivoOriginal",
                table: "Anexos",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(255)",
                oldMaxLength: 255);

            migrationBuilder.AlterColumn<string>(
                name: "MimeType",
                table: "Anexos",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100);

            migrationBuilder.AlterColumn<string>(
                name: "HashSha256",
                table: "Anexos",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64);

            migrationBuilder.AlterColumn<string>(
                name: "CaminhoArquivo",
                table: "Anexos",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(500)",
                oldMaxLength: 500);

            migrationBuilder.AlterColumn<string>(
                name: "TipoAlerta",
                table: "AlertasWhatsappEnviados",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(50)",
                oldMaxLength: 50);

            migrationBuilder.AlterColumn<string>(
                name: "Telefone",
                table: "AlertasWhatsappEnviados",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(30)",
                oldMaxLength: 30);

            migrationBuilder.AlterColumn<string>(
                name: "ChaveReferencia",
                table: "AlertasWhatsappEnviados",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.AlterColumn<string>(
                name: "TipoAlerta",
                table: "AlertasDigitaisEnviados",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(50)",
                oldMaxLength: 50);

            migrationBuilder.AlterColumn<string>(
                name: "ChaveReferencia",
                table: "AlertasDigitaisEnviados",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.AlterColumn<string>(
                name: "Canal",
                table: "AlertasDigitaisEnviados",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20);

            migrationBuilder.CreateIndex(
                name: "IX_AnexoVinculos_AnexoId",
                table: "AnexoVinculos",
                column: "AnexoId");
        }
    }
}
