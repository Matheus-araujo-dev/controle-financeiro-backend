using ControleFinanceiro.Domain.Conciliacao;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ImportacaoFaturaConfiguration : IEntityTypeConfiguration<ImportacaoFatura>
{
    public void Configure(EntityTypeBuilder<ImportacaoFatura> builder)
    {
        builder.ToTable("importacoes_fatura");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.UpdatedAtUtc).IsConcurrencyToken();
        builder.Property(x => x.NomeArquivo).HasMaxLength(255).IsRequired();
        builder.Property(x => x.Formato).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(x => x.ChaveArquivo).HasMaxLength(100);
        builder.Property(x => x.HashArquivo).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Etapa).HasMaxLength(20).IsRequired();
        builder.Property(x => x.ErroCodigo).HasMaxLength(60);
        builder.Property(x => x.ErroMensagem).HasMaxLength(1000);
        builder.Ignore(x => x.ArquivoParaRemover);
        // Fila do trabalhador: poucas linhas em "Processando", consultadas sem filtro de família.
        builder.HasIndex(x => new { x.Status, x.CreatedAtUtc });
        builder.HasIndex(x => new { x.FamiliaId, x.HashArquivo });
    }
}
