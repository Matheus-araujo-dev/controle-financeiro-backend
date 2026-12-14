using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ControleFinanceiro.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class R2IndicesPorFamiliaEIntegridade : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // R2-BE-37: antes do índice único, resolve vínculos duplicados (a mesma movimentação em
            // mais de um item de extrato da família). Fica o vínculo mais antigo (criação, depois Id);
            // os demais perdem só o vínculo: continuam com o mesmo status e guardam a movimentação
            // como sugestão quando não tinham outra, para a revisão manual. Nenhuma linha é apagada.
            migrationBuilder.Sql("""
                WITH duplicados AS (
                    SELECT "Id",
                           ROW_NUMBER() OVER (
                               PARTITION BY "FamiliaId", "MovimentacaoVinculadaId"
                               ORDER BY "CreatedAtUtc", "Id") AS ordem
                    FROM itens_conciliacao
                    WHERE "MovimentacaoVinculadaId" IS NOT NULL
                )
                UPDATE itens_conciliacao AS i
                SET "SugestaoMovimentacaoId" = COALESCE(i."SugestaoMovimentacaoId", i."MovimentacaoVinculadaId"),
                    "MovimentacaoVinculadaId" = NULL
                FROM duplicados AS d
                WHERE d."Id" = i."Id" AND d.ordem > 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_metas_orcamento_contas_gerenciais_ContaGerencialId",
                table: "metas_orcamento");

            migrationBuilder.DropIndex(
                name: "IX_transferencias_DataTransferencia",
                table: "transferencias");

            migrationBuilder.DropIndex(
                name: "IX_transferencias_FamiliaId",
                table: "transferencias");

            migrationBuilder.DropIndex(
                name: "IX_regras_recorrencia_FamiliaId",
                table: "regras_recorrencia");

            migrationBuilder.DropIndex(
                name: "IX_regras_recorrencia_TipoLancamento_Ativa",
                table: "regras_recorrencia");

            migrationBuilder.DropIndex(
                name: "IX_pessoas_Ativo_Nome",
                table: "pessoas");

            migrationBuilder.DropIndex(
                name: "IX_pessoas_FamiliaId",
                table: "pessoas");

            migrationBuilder.DropIndex(
                name: "IX_pessoas_Nome",
                table: "pessoas");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_ContaBancariaId_DataMovimentacao",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_DataMovimentacao",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_FamiliaId",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_Natureza_StatusMovimentacaoId_Dat~",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_StatusMovimentacaoId_DataMoviment~",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_metas_orcamento_FamiliaId",
                table: "metas_orcamento");

            migrationBuilder.DropIndex(
                name: "IX_memorias_estabelecimento_FamiliaId",
                table: "memorias_estabelecimento");

            migrationBuilder.DropIndex(
                name: "IX_itens_conciliacao_MovimentacaoVinculadaId",
                table: "itens_conciliacao");

            migrationBuilder.DropIndex(
                name: "IX_importacoes_fatura_FamiliaId",
                table: "importacoes_fatura");

            migrationBuilder.DropIndex(
                name: "IX_fechamentos_mensais_FamiliaId",
                table: "fechamentos_mensais");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_DataEmissao",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_DataVencimento",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_FamiliaId",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_PagadorId_StatusContaId",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_StatusContaId_DataVencimento",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_pagar_FamiliaId",
                table: "contas_pagar");

            migrationBuilder.DropIndex(
                name: "IX_consumos_llm_diarios_FamiliaId",
                table: "consumos_llm_diarios");

            migrationBuilder.DropIndex(
                name: "IX_conciliacoes_FamiliaId",
                table: "conciliacoes");

            migrationBuilder.DropIndex(
                name: "IX_chaves_idempotencia_FamiliaId",
                table: "chaves_idempotencia");

            migrationBuilder.CreateIndex(
                name: "IX_transferencias_FamiliaId_DataTransferencia",
                table: "transferencias",
                columns: new[] { "FamiliaId", "DataTransferencia" });

            migrationBuilder.CreateIndex(
                name: "IX_regras_recorrencia_FamiliaId_TipoLancamento_Ativa",
                table: "regras_recorrencia",
                columns: new[] { "FamiliaId", "TipoLancamento", "Ativa" });

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_FamiliaId_Ativo_Nome",
                table: "pessoas",
                columns: new[] { "FamiliaId", "Ativo", "Nome" });

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_FamiliaId_Nome",
                table: "pessoas",
                columns: new[] { "FamiliaId", "Nome" });

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_ContaBancariaId",
                table: "movimentacoes_financeiras",
                column: "ContaBancariaId");

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_FamiliaId_ContaBancariaId_DataMov~",
                table: "movimentacoes_financeiras",
                columns: new[] { "FamiliaId", "ContaBancariaId", "DataMovimentacao" });

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_FamiliaId_DataMovimentacao",
                table: "movimentacoes_financeiras",
                columns: new[] { "FamiliaId", "DataMovimentacao" });

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_FamiliaId_Natureza_StatusMoviment~",
                table: "movimentacoes_financeiras",
                columns: new[] { "FamiliaId", "Natureza", "StatusMovimentacaoId", "DataMovimentacao" });

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_FamiliaId_StatusMovimentacaoId_Da~",
                table: "movimentacoes_financeiras",
                columns: new[] { "FamiliaId", "StatusMovimentacaoId", "DataMovimentacao" });

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_StatusMovimentacaoId",
                table: "movimentacoes_financeiras",
                column: "StatusMovimentacaoId");

            migrationBuilder.CreateIndex(
                name: "IX_itens_conciliacao_FamiliaId_MovimentacaoVinculadaId",
                table: "itens_conciliacao",
                columns: new[] { "FamiliaId", "MovimentacaoVinculadaId" },
                unique: true,
                filter: "\"MovimentacaoVinculadaId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_convites_familia_EmailConvidado",
                table: "convites_familia",
                column: "EmailConvidado");

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_FamiliaId_DataEmissao",
                table: "contas_receber",
                columns: new[] { "FamiliaId", "DataEmissao" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_FamiliaId_DataVencimento",
                table: "contas_receber",
                columns: new[] { "FamiliaId", "DataVencimento" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_FamiliaId_PagadorId_StatusContaId",
                table: "contas_receber",
                columns: new[] { "FamiliaId", "PagadorId", "StatusContaId" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_FamiliaId_StatusContaId_DataVencimento",
                table: "contas_receber",
                columns: new[] { "FamiliaId", "StatusContaId", "DataVencimento" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_PagadorId",
                table: "contas_receber",
                column: "PagadorId");

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_StatusContaId",
                table: "contas_receber",
                column: "StatusContaId");

            migrationBuilder.CreateIndex(
                name: "IX_audit_trail_entries_OccurredAtUtc",
                table: "audit_trail_entries",
                column: "OccurredAtUtc");

            migrationBuilder.AddForeignKey(
                name: "FK_metas_orcamento_contas_gerenciais_ContaGerencialId",
                table: "metas_orcamento",
                column: "ContaGerencialId",
                principalTable: "contas_gerenciais",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // R2-BE-40: e-mail de usuário único sem diferenciar maiúsculas. Contas duplicadas não são
            // fundidas nem alteradas por migration: havendo duplicata, o índice único NÃO é criado, a
            // migration segue e deixa um aviso no log do banco. Depois de resolver as duplicatas à
            // mão, o mesmo CREATE UNIQUE INDEX pode ser executado (ver docs/SEGURANCA_ISOLAMENTO_E_SESSAO.md).
            migrationBuilder.Sql("""
                DO $$
                DECLARE
                    duplicados integer;
                BEGIN
                    SELECT COUNT(*) INTO duplicados FROM (
                        SELECT lower("Email") FROM usuarios GROUP BY lower("Email") HAVING COUNT(*) > 1
                    ) AS d;

                    IF duplicados = 0 THEN
                        CREATE UNIQUE INDEX IF NOT EXISTS "UX_usuarios_Email_normalizado" ON usuarios (lower("Email"));
                    ELSE
                        RAISE WARNING 'R2-BE-40: % e-mail(s) de usuario duplicado(s); indice unico UX_usuarios_Email_normalizado NAO foi criado.', duplicados;
                    END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP INDEX IF EXISTS "UX_usuarios_Email_normalizado";""");

            migrationBuilder.DropForeignKey(
                name: "FK_metas_orcamento_contas_gerenciais_ContaGerencialId",
                table: "metas_orcamento");

            migrationBuilder.DropIndex(
                name: "IX_transferencias_FamiliaId_DataTransferencia",
                table: "transferencias");

            migrationBuilder.DropIndex(
                name: "IX_regras_recorrencia_FamiliaId_TipoLancamento_Ativa",
                table: "regras_recorrencia");

            migrationBuilder.DropIndex(
                name: "IX_pessoas_FamiliaId_Ativo_Nome",
                table: "pessoas");

            migrationBuilder.DropIndex(
                name: "IX_pessoas_FamiliaId_Nome",
                table: "pessoas");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_ContaBancariaId",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_FamiliaId_ContaBancariaId_DataMov~",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_FamiliaId_DataMovimentacao",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_FamiliaId_Natureza_StatusMoviment~",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_FamiliaId_StatusMovimentacaoId_Da~",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_movimentacoes_financeiras_StatusMovimentacaoId",
                table: "movimentacoes_financeiras");

            migrationBuilder.DropIndex(
                name: "IX_itens_conciliacao_FamiliaId_MovimentacaoVinculadaId",
                table: "itens_conciliacao");

            migrationBuilder.DropIndex(
                name: "IX_convites_familia_EmailConvidado",
                table: "convites_familia");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_FamiliaId_DataEmissao",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_FamiliaId_DataVencimento",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_FamiliaId_PagadorId_StatusContaId",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_FamiliaId_StatusContaId_DataVencimento",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_PagadorId",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_contas_receber_StatusContaId",
                table: "contas_receber");

            migrationBuilder.DropIndex(
                name: "IX_audit_trail_entries_OccurredAtUtc",
                table: "audit_trail_entries");

            migrationBuilder.CreateIndex(
                name: "IX_transferencias_DataTransferencia",
                table: "transferencias",
                column: "DataTransferencia");

            migrationBuilder.CreateIndex(
                name: "IX_transferencias_FamiliaId",
                table: "transferencias",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_regras_recorrencia_FamiliaId",
                table: "regras_recorrencia",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_regras_recorrencia_TipoLancamento_Ativa",
                table: "regras_recorrencia",
                columns: new[] { "TipoLancamento", "Ativa" });

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_Ativo_Nome",
                table: "pessoas",
                columns: new[] { "Ativo", "Nome" });

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_FamiliaId",
                table: "pessoas",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_pessoas_Nome",
                table: "pessoas",
                column: "Nome");

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_ContaBancariaId_DataMovimentacao",
                table: "movimentacoes_financeiras",
                columns: new[] { "ContaBancariaId", "DataMovimentacao" });

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_DataMovimentacao",
                table: "movimentacoes_financeiras",
                column: "DataMovimentacao");

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_FamiliaId",
                table: "movimentacoes_financeiras",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_Natureza_StatusMovimentacaoId_Dat~",
                table: "movimentacoes_financeiras",
                columns: new[] { "Natureza", "StatusMovimentacaoId", "DataMovimentacao" });

            migrationBuilder.CreateIndex(
                name: "IX_movimentacoes_financeiras_StatusMovimentacaoId_DataMoviment~",
                table: "movimentacoes_financeiras",
                columns: new[] { "StatusMovimentacaoId", "DataMovimentacao" });

            migrationBuilder.CreateIndex(
                name: "IX_metas_orcamento_FamiliaId",
                table: "metas_orcamento",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_memorias_estabelecimento_FamiliaId",
                table: "memorias_estabelecimento",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_itens_conciliacao_MovimentacaoVinculadaId",
                table: "itens_conciliacao",
                column: "MovimentacaoVinculadaId");

            migrationBuilder.CreateIndex(
                name: "IX_importacoes_fatura_FamiliaId",
                table: "importacoes_fatura",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_fechamentos_mensais_FamiliaId",
                table: "fechamentos_mensais",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_DataEmissao",
                table: "contas_receber",
                column: "DataEmissao");

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_DataVencimento",
                table: "contas_receber",
                column: "DataVencimento");

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_FamiliaId",
                table: "contas_receber",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_PagadorId_StatusContaId",
                table: "contas_receber",
                columns: new[] { "PagadorId", "StatusContaId" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_receber_StatusContaId_DataVencimento",
                table: "contas_receber",
                columns: new[] { "StatusContaId", "DataVencimento" });

            migrationBuilder.CreateIndex(
                name: "IX_contas_pagar_FamiliaId",
                table: "contas_pagar",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_consumos_llm_diarios_FamiliaId",
                table: "consumos_llm_diarios",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_conciliacoes_FamiliaId",
                table: "conciliacoes",
                column: "FamiliaId");

            migrationBuilder.CreateIndex(
                name: "IX_chaves_idempotencia_FamiliaId",
                table: "chaves_idempotencia",
                column: "FamiliaId");

            migrationBuilder.AddForeignKey(
                name: "FK_metas_orcamento_contas_gerenciais_ContaGerencialId",
                table: "metas_orcamento",
                column: "ContaGerencialId",
                principalTable: "contas_gerenciais",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
