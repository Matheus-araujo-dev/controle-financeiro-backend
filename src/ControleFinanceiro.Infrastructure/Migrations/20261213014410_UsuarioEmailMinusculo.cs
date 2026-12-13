using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UsuarioEmailMinusculo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // LOG-18: e-mail do usuário em minúsculas, como o do convite, para o convite casar no login.
            migrationBuilder.Sql("""UPDATE usuarios SET "Email" = lower(btrim("Email")) WHERE "Email" <> lower(btrim("Email"));""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sem volta: a grafia original do e-mail não é guardada.
        }
    }
}
