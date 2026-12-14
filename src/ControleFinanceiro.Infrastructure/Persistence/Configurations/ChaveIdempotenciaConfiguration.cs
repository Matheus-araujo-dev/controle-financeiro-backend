using ControleFinanceiro.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ChaveIdempotenciaConfiguration : IEntityTypeConfiguration<ChaveIdempotencia>
{
    public void Configure(EntityTypeBuilder<ChaveIdempotencia> builder)
    {
        builder.ToTable("chaves_idempotencia");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Operacao).HasMaxLength(ChaveIdempotencia.TamanhoMaximoOperacao).IsRequired();
        builder.Property(x => x.Chave).HasMaxLength(ChaveIdempotencia.TamanhoMaximoChave).IsRequired();
        builder.Property(x => x.HashCorpo).HasMaxLength(ChaveIdempotencia.TamanhoHashCorpo);
        // Duas requisições com a mesma chave: a segunda esbarra no índice e devolve o recurso da primeira.
        builder.HasIndex(x => new { x.FamiliaId, x.Operacao, x.Chave }).IsUnique();
    }
}
