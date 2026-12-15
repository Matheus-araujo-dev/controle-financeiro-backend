using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class AuditTrailEntryConfiguration : IEntityTypeConfiguration<AuditTrailEntry>
{
    public void Configure(EntityTypeBuilder<AuditTrailEntry> builder)
    {
        builder.ToTable("audit_trail_entries");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.EntityName)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.Action)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(x => x.ExecutedBy)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.Origem)
            .HasMaxLength(ControleFinanceiro.SharedKernel.Common.OrigemAuditoria.TamanhoMaximo);

        builder.HasIndex(x => new { x.EntityName, x.EntityId });

        // Expurgo e anonimização por família (LGPD).
        builder.HasIndex(x => new { x.FamiliaId, x.OccurredAtUtc });
        // R2-BE-47: a limpeza por retenção apaga por data, em todas as famílias.
        builder.HasIndex(x => x.OccurredAtUtc);
    }
}
