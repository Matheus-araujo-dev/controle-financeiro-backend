using ControleFinanceiro.Domain.Anexos;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class AnexoVinculoConfiguration : IEntityTypeConfiguration<AnexoVinculo>
{
    public void Configure(EntityTypeBuilder<AnexoVinculo> builder)
    {
        // Nome atual da tabela no banco: a configuração não era aplicada (INT-21) e a tabela foi criada pela convenção.
        builder.ToTable("AnexoVinculos");
        builder.HasKey(x => x.Id);
        // Gravado como inteiro desde a criação da tabela; mantido para não converter dados existentes.
        builder.Property(x => x.TipoEntidade).IsRequired();
        builder.HasIndex(x => new { x.AnexoId, x.TipoEntidade, x.EntidadeId }).IsUnique();
        builder.HasIndex(x => new { x.TipoEntidade, x.EntidadeId });
    }
}