using ControleFinanceiro.Infrastructure.Armazenamento;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ArquivoArmazenadoConfiguration : IEntityTypeConfiguration<ArquivoArmazenado>
{
    public void Configure(EntityTypeBuilder<ArquivoArmazenado> builder)
    {
        builder.ToTable(ArquivosBanco.Tabela);
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Categoria).HasMaxLength(40).IsRequired();
        builder.Property(x => x.NomeArquivo).HasMaxLength(255).IsRequired();
        builder.Property(x => x.ContentType).HasMaxLength(150).IsRequired();
        builder.Property(x => x.Conteudo).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        // Limpeza dos arquivos do agente por idade (SEG-16) e por categoria.
        builder.HasIndex(x => new { x.Categoria, x.CreatedAtUtc });
    }
}
