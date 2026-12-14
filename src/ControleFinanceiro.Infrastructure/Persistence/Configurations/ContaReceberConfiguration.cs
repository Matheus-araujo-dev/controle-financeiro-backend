using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Cadastros.ContasBancarias;
using ControleFinanceiro.Domain.Cadastros.FormasPagamento;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ContaReceberConfiguration : IEntityTypeConfiguration<ContaReceber>
{
    public void Configure(EntityTypeBuilder<ContaReceber> builder)
    {
        builder.ToTable("contas_receber");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.NumeroDocumento)
            .HasMaxLength(80);

        builder.Property(x => x.Descricao)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.Observacao)
            .HasMaxLength(1000);

        builder.Property(x => x.Origem)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(x => x.ValorOriginal).HasPrecision(18, 2);
        builder.Property(x => x.ValorDesconto).HasPrecision(18, 2);
        builder.Property(x => x.ValorJuros).HasPrecision(18, 2);
        builder.Property(x => x.ValorMulta).HasPrecision(18, 2);
        builder.Property(x => x.ValorLiquido).HasPrecision(18, 2);

        builder.Ignore(x => x.Rateios);

        // R2-BE-36: toda consulta filtra pela família (filtro de tenant), então os índices de data e
        // de status começam por FamiliaId, como em contas a pagar (PERF-11).
        builder.HasIndex("FamiliaId", "DataVencimento");
        builder.HasIndex("FamiliaId", "DataEmissao");
        builder.HasIndex("FamiliaId", "StatusContaId", "DataVencimento");
        builder.HasIndex("FamiliaId", "PagadorId", "StatusContaId");
        builder.HasIndex(x => x.RegraRecorrenciaId);
        // INT-09: uma ocorrência gerada por regra e mês; gerações simultâneas não duplicam.
        builder.HasIndex(x => new { x.RegraRecorrenciaId, x.CompetenciaRecorrencia })
            .IsUnique()
            .HasFilter("\"CompetenciaRecorrencia\" IS NOT NULL");

        builder.HasOne<Pessoa>()
            .WithMany()
            .HasForeignKey(x => x.PagadorId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Pessoa>()
            .WithMany()
            .HasForeignKey(x => x.RecebedorId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<FormaPagamento>()
            .WithMany()
            .HasForeignKey(x => x.FormaPagamentoId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Cartao>()
            .WithMany()
            .HasForeignKey(x => x.CartaoId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ContaBancaria>()
            .WithMany()
            .HasForeignKey(x => x.ContaBancariaId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<StatusConta>()
            .WithMany()
            .HasForeignKey(x => x.StatusContaId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<RegraRecorrencia>()
            .WithMany()
            .HasForeignKey(x => x.RegraRecorrenciaId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(x => x.TipoContaVinculada)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.HasIndex(x => x.ContaVinculadaId);
        builder.HasIndex(x => x.GrupoReembolsoId).HasFilter("\"GrupoReembolsoId\" IS NOT NULL");
        builder.HasIndex(x => x.GrupoRecebedoresId).HasFilter("\"GrupoRecebedoresId\" IS NOT NULL");
    }
}
