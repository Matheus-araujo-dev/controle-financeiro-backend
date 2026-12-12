using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ConfirmacaoAgenteConfiguration : IEntityTypeConfiguration<ConfirmacaoAgente>
{
    public void Configure(EntityTypeBuilder<ConfirmacaoAgente> builder)
    {
        builder.ToTable("confirmacoes_agente");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Ferramenta).HasMaxLength(100).IsRequired();
        builder.Property(x => x.CodigoHash).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Impressao).HasMaxLength(64).IsRequired();
        builder.Property(x => x.ExpiraEmUtc).IsRequired();

        builder.HasIndex(x => x.CodigoHash).IsUnique()
            .HasDatabaseName("IX_confirmacoes_agente_codigo_hash");
        builder.HasIndex(x => x.ExpiraEmUtc)
            .HasDatabaseName("IX_confirmacoes_agente_expira_em");
    }
}
