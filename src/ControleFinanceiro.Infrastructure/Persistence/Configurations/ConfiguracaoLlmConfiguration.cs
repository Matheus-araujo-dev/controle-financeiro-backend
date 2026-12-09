using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ConfiguracaoLlmConfiguration : IEntityTypeConfiguration<ConfiguracaoLlm>
{
    public void Configure(EntityTypeBuilder<ConfiguracaoLlm> builder)
    {
        builder.ToTable("configuracoes_llm");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Provider).HasMaxLength(50).IsRequired();
        builder.Property(x => x.BaseUrl).HasMaxLength(500);
        builder.Property(x => x.FastModel).HasMaxLength(200).IsRequired();
        builder.Property(x => x.ReasoningModel).HasMaxLength(200).IsRequired();
        builder.Property(x => x.MaxTokens).IsRequired();
        builder.Property(x => x.Enabled).IsRequired();
        builder.Property(x => x.ChaveUltimos4).HasMaxLength(4);

        // Uma configuração por família.
        builder.HasIndex(x => x.FamiliaId).IsUnique()
            .HasDatabaseName("IX_configuracoes_llm_familia_unique");
    }
}
