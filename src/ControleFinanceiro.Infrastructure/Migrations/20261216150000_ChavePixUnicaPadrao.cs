using ControleFinanceiro.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <summary>
    /// Só dados: pessoas com exatamente uma chave Pix e nenhuma marcada como padrão passam a ter
    /// essa chave como padrão. Pessoas com mais de uma chave e nenhuma padrão NÃO são tocadas —
    /// a escolha fica para o usuário ao editar a pessoa. Idempotente.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261216150000_ChavePixUnicaPadrao")]
    public partial class ChavePixUnicaPadrao : Migration
    {
        public const string Sql = """
            UPDATE pessoas_chaves_pix AS c
               SET "Padrao" = TRUE
             WHERE c."Padrao" = FALSE
               AND (SELECT COUNT(*) FROM pessoas_chaves_pix o WHERE o."PessoaId" = c."PessoaId") = 1;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Sem volta: não há como distinguir as chaves marcadas aqui das marcadas pelo usuário.
        }
    }
}
