using ControleFinanceiro.Domain.Cadastros.ContasBancarias;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ContaBancariaConfiguration : IEntityTypeConfiguration<ContaBancaria>
{
    public void Configure(EntityTypeBuilder<ContaBancaria> builder)
    {
        builder.ToTable("contas_bancarias");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Nome)
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(x => x.Banco)
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(x => x.Agencia)
            .HasMaxLength(50);

        builder.Property(x => x.NumeroConta)
            .HasMaxLength(50);

        builder.Property(x => x.TipoConta)
            .HasMaxLength(50);

        builder.Property(x => x.SaldoInicial)
            .HasColumnType("decimal(18,2)")
            .IsRequired();

        builder.Property(x => x.DataSaldoInicial)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.LimiteCartoesCompartilhado)
            .HasColumnType("decimal(18,2)");

        builder.Property(x => x.Icone)
            .HasMaxLength(100);

        builder.Property(x => x.Cor)
            .HasMaxLength(20);

        builder.HasOne<ControleFinanceiro.Domain.Cadastros.Pessoas.Pessoa>()
            .WithMany()
            .HasForeignKey(x => x.ResponsavelPessoaId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.ResponsavelPessoaId);
    }
}
