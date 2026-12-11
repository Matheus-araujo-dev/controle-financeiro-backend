using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CleanAdditionalPayerDuplicatesAndBackfill : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Esvaziada de propósito. A versão original apagava contas a pagar de cartão por
            // critérios amplos demais (compras lançadas à mão e divididas entre pagadores,
            // compras idênticas no mesmo dia, compras diferentes de mesmo valor), sem registro
            // na auditoria. Ela já rodou nos bancos existentes; mantemos a migration no
            // histórico, mas um banco novo ou restaurado não deve repetir a exclusão.
            // Duplicatas provadas pela chave de importação continuam tratadas por
            // FixDuplicateImportAndUniqueIndex. Ver docs/CODE_REVIEW.md.
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Data cleanup is not reversible.
        }
    }
}
