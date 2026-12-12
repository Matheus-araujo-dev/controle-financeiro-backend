using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ConsumoLlmDiarioConfiguration : IEntityTypeConfiguration<ConsumoLlmDiario>
{
    public void Configure(EntityTypeBuilder<ConsumoLlmDiario> builder)
    {
        builder.ToTable("consumos_llm_diarios");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Data).IsRequired();
        builder.Property(x => x.TokensEntrada).IsRequired();
        builder.Property(x => x.TokensSaida).IsRequired();
        builder.Property(x => x.Chamadas).IsRequired();
        builder.Ignore(x => x.TotalTokens);

        // Uma linha por família e dia: o incremento é atômico sobre ela.
        builder.HasIndex(x => new { x.FamiliaId, x.Data }).IsUnique()
            .HasDatabaseName("IX_consumos_llm_diarios_familia_data");
    }
}
