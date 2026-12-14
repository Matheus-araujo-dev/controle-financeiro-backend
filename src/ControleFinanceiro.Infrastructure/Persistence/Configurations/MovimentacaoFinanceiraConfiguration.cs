using ControleFinanceiro.Domain.Cadastros.ContasBancarias;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class MovimentacaoFinanceiraConfiguration : IEntityTypeConfiguration<MovimentacaoFinanceira>
{
    public void Configure(EntityTypeBuilder<MovimentacaoFinanceira> builder)
    {
        builder.ToTable("movimentacoes_financeiras");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Tipo)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.Natureza)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.Valor)
            .HasPrecision(18, 2)
            .IsRequired();

        builder.Property(x => x.Observacao)
            .HasMaxLength(1000);

        // R2-BE-36: índices de período começam por FamiliaId (o filtro de tenant está em toda consulta).
        builder.HasIndex("FamiliaId", "DataMovimentacao");
        builder.HasIndex(x => x.ContaPagarId);
        builder.HasIndex(x => x.ContaReceberId);
        builder.HasIndex("FamiliaId", "Natureza", "StatusMovimentacaoId", "DataMovimentacao");

        builder.HasIndex("FamiliaId", "StatusMovimentacaoId", "DataMovimentacao");
        builder.HasIndex("FamiliaId", "ContaBancariaId", "DataMovimentacao");

        builder.HasOne<ContaBancaria>()
            .WithMany()
            .HasForeignKey(x => x.ContaBancariaId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ContaPagar>()
            .WithMany()
            .HasForeignKey(x => x.ContaPagarId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ContaReceber>()
            .WithMany()
            .HasForeignKey(x => x.ContaReceberId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<FaturaCartao>()
            .WithMany()
            .HasForeignKey(x => x.FaturaCartaoId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<StatusMovimentacao>()
            .WithMany()
            .HasForeignKey(x => x.StatusMovimentacaoId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Transferencia>()
            .WithMany()
            .HasForeignKey(x => x.TransferenciaId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.TransferenciaId);
    }
}
