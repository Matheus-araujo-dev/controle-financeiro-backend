using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class PessoaConfiguration : IEntityTypeConfiguration<Pessoa>
{
    public void Configure(EntityTypeBuilder<Pessoa> builder)
    {
        builder.ToTable("pessoas");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Nome)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.TipoPessoa)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.CpfCnpj)
            .HasMaxLength(20);

        builder.Property(x => x.Email)
            .HasMaxLength(200);

        builder.Property(x => x.Telefone)
            .HasMaxLength(50);

        builder.Property(x => x.Observacao)
            .HasMaxLength(1000);

        // Situação (Cadastrada/Avulsa/Arquivada); a migration preenche a partir de Ativo.
        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired()
            .HasDefaultValue(StatusPessoa.Cadastrada)
            .HasSentinel(StatusPessoa.Cadastrada);
        builder.Ignore(x => x.EhAvulsa);
        builder.HasIndex("FamiliaId", "Status");

        builder.Property(x => x.EhPagador).IsRequired().HasDefaultValue(true);
        builder.Property(x => x.EhRecebedor).IsRequired().HasDefaultValue(true);

        // Único por família: o mesmo CNPJ (concessionária, escola) existe em várias famílias.
        builder.HasIndex(x => new { x.FamiliaId, x.CpfCnpj })
            .IsUnique()
            .HasFilter("\"CpfCnpj\" IS NOT NULL AND \"ExcluidoEmUtc\" IS NULL");

        // R2-BE-36: listagem e busca por nome sempre dentro da família.
        builder.HasIndex("FamiliaId", "Nome");
        builder.HasIndex("FamiliaId", "Ativo", "Nome");

        builder.Property(x => x.ContaGerencialDespesaId);
        builder.Property(x => x.ContaGerencialReceitaId);

        builder.HasOne<ContaGerencial>()
            .WithMany()
            .HasForeignKey(x => x.ContaGerencialDespesaId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        builder.HasOne<ContaGerencial>()
            .WithMany()
            .HasForeignKey(x => x.ContaGerencialReceitaId)
            .OnDelete(DeleteBehavior.Restrict)
            .IsRequired(false);

        builder.HasMany(x => x.ChavesPix)
            .WithOne()
            .HasForeignKey(x => x.PessoaId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
