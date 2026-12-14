using ControleFinanceiro.Domain.Cadastros.Cartoes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class CartaoConfiguration : IEntityTypeConfiguration<Cartao>
{
    public void Configure(EntityTypeBuilder<Cartao> builder)
    {
        builder.ToTable("cartoes");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Nome)
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(x => x.Bandeira)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(x => x.NumeroFinal)
            .HasMaxLength(4)
            .IsRequired();

        builder.Property(x => x.LimiteCredito)
            .HasColumnType("decimal(18,2)");

        builder.Property(x => x.Icone)
            .HasMaxLength(100);

        builder.Property(x => x.Cor)
            .HasMaxLength(20);

        builder.HasOne<ControleFinanceiro.Domain.Cadastros.ContasBancarias.ContaBancaria>()
            .WithMany()
            .HasForeignKey(x => x.ContaBancariaPagamentoPadraoId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ControleFinanceiro.Domain.Cadastros.Pessoas.Pessoa>()
            .WithMany()
            .HasForeignKey(x => x.RecebedorPadraoFaturaId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ControleFinanceiro.Domain.Cadastros.Pessoas.Pessoa>()
            .WithMany()
            .HasForeignKey(x => x.PagadorPadraoId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ControleFinanceiro.Domain.Cadastros.FormasPagamento.FormaPagamento>()
            .WithMany()
            .HasForeignKey(x => x.FormaPagamentoPadraoFaturaId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
