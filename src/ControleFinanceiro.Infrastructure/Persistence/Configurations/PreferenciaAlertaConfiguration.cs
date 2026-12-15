using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class PreferenciaAlertaConfiguration : IEntityTypeConfiguration<PreferenciaAlerta>
{
    public void Configure(EntityTypeBuilder<PreferenciaAlerta> builder)
    {
        builder.ToTable("PreferenciasAlerta");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Tipo).HasMaxLength(50).IsRequired();
        builder.Property(x => x.AntecedenciasDias).HasMaxLength(100).IsRequired();
        builder.Ignore(x => x.Antecedencias);

        builder.HasIndex(x => new { x.UsuarioId, x.FamiliaId, x.Tipo }).IsUnique()
            .HasDatabaseName("IX_preferencias_alerta_usuario_tipo");
        builder.HasIndex(x => x.FamiliaId)
            .HasDatabaseName("IX_preferencias_alerta_familia");
    }
}
