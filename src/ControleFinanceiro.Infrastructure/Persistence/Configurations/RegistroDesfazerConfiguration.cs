using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class RegistroDesfazerConfiguration : IEntityTypeConfiguration<RegistroDesfazer>
{
    public void Configure(EntityTypeBuilder<RegistroDesfazer> builder)
    {
        builder.ToTable("registros_desfazer");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Entidade).HasMaxLength(300).IsRequired();
        builder.Property(x => x.Acao).HasMaxLength(20).IsRequired();
        builder.HasIndex(x => new { x.OperacaoId, x.Ordem });
        builder.HasIndex(x => x.OcorridoEmUtc);
    }
}
