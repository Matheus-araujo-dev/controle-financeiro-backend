using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class MuseLlmSolicitacaoConfiguration : IEntityTypeConfiguration<MuseLlmSolicitacao>
{
    public void Configure(EntityTypeBuilder<MuseLlmSolicitacao> builder)
    {
        builder.ToTable("muse_llm_solicitacoes");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RequestJson).IsRequired();
        builder.Property(x => x.Status).IsRequired();
        builder.Property(x => x.CriadaEm).IsRequired();
        builder.Property(x => x.ExpiraEm).IsRequired();

        // Consultas do worker: pendentes da família, por expiração.
        builder.HasIndex(x => x.Status)
            .HasDatabaseName("IX_muse_llm_solicitacoes_status");
        builder.HasIndex(x => x.ExpiraEm)
            .HasDatabaseName("IX_muse_llm_solicitacoes_expira_em");
    }
}
