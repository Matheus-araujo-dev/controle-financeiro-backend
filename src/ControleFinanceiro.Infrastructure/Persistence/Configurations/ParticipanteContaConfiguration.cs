using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ParticipanteContaConfiguration : IEntityTypeConfiguration<ParticipanteConta>
{
    public void Configure(EntityTypeBuilder<ParticipanteConta> builder)
    {
        builder.ToTable("participantes_conta");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.TipoLancamento)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.Valor)
            .HasPrecision(18, 2)
            .IsRequired();

        builder.Property(x => x.Percentual)
            .HasPrecision(9, 4)
            .IsRequired();

        builder.HasOne<ContaPagar>()
            .WithMany()
            .HasForeignKey(x => x.ContaPagarId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<ContaReceber>()
            .WithMany()
            .HasForeignKey(x => x.ContaReceberId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Pessoa>()
            .WithMany()
            .HasForeignKey(x => x.PessoaId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.ContaPagarId);
        builder.HasIndex(x => x.ContaReceberId);
        builder.HasIndex(x => x.PessoaId);
    }
}
