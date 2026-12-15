using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Cadastros.ContasBancarias;
using ControleFinanceiro.Domain.Cadastros.FormasPagamento;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using ControleFinanceiro.Domain.PlanejamentoCompras;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ContaPagarConfiguration : IEntityTypeConfiguration<ContaPagar>
{
    public void Configure(EntityTypeBuilder<ContaPagar> builder)
    {
        builder.ToTable("contas_pagar");

        builder.HasKey(x => x.Id);
        // Concorrência otimista só pelo ConcurrencyStamp (AppDbContext), como ContaReceber (CC-11).

        builder.Property(x => x.NumeroDocumento)
            .HasMaxLength(80);

        builder.Property(x => x.Descricao)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(x => x.Observacao)
            .HasMaxLength(1000);

        builder.Property(x => x.ChaveSerieImportacaoCartao)
            .HasMaxLength(180);

        builder.Property(x => x.CodigoPagamento)
            .HasMaxLength(CodigoPagamento.TamanhoMaximo);

        builder.Property(x => x.TipoCodigoPagamento)
            .HasConversion<string>()
            .HasMaxLength(30);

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

        // PERF-11: toda consulta filtra pela família (filtro de tenant), então os índices de data
        // começam por FamiliaId.
        builder.HasIndex("FamiliaId", "DataVencimento");
        builder.HasIndex("FamiliaId", "StatusContaId", "DataVencimento");
        builder.HasIndex("FamiliaId", "DataEmissao");
        // R2-BE-08: conta gerada por parcela de plano.
        builder.HasOne<Plano>()
            .WithMany()
            .HasForeignKey(x => x.PlanoId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.PlanoId).HasFilter("\"PlanoId\" IS NOT NULL");
        builder.HasIndex(x => x.RegraRecorrenciaId);
        // INT-09: uma ocorrência gerada por regra e mês; gerações simultâneas não duplicam.
        builder.HasIndex(x => new { x.RegraRecorrenciaId, x.CompetenciaRecorrencia })
            .IsUnique()
            .HasFilter("\"CompetenciaRecorrencia\" IS NOT NULL");
        builder.HasIndex(x => x.PagadorId);
        builder.HasIndex(x => x.GrupoParcelamentoId);

        builder.HasIndex("RecebedorId", "StatusContaId");
        // Sincronização/liquidação de fatura filtra por CartaoId + StatusContaId.
        builder.HasIndex(x => new { x.CartaoId, x.StatusContaId })
            .HasFilter("\"CartaoId\" IS NOT NULL");
        builder.HasIndex(x => x.OrigemImportacaoWhatsappId);
        // INT-46: nome curto; o calculado tinha 86 caracteres e o Postgres o truncava diferente do EF.
        builder.HasIndex(x => new { x.CartaoId, x.ChaveSerieImportacaoCartao, x.NumeroParcela, x.QuantidadeParcelas, x.DataVencimento })
            .HasDatabaseName("UX_contas_pagar_chave_importacao_cartao")
            .IsUnique()
            .HasFilter("\"CartaoId\" IS NOT NULL AND \"ChaveSerieImportacaoCartao\" IS NOT NULL AND \"ExcluidoEmUtc\" IS NULL");
        builder.HasIndex(x => x.NumeroDocumento);

        builder.HasOne<Pessoa>()
            .WithMany()
            .HasForeignKey(x => x.RecebedorId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Pessoa>()
            .WithMany()
            .HasForeignKey(x => x.PagadorId)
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

        builder.HasOne<PlanejamentoCompra>()
            .WithMany()
            .HasForeignKey(x => x.OrigemCompraPlanejadaId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ImportacaoWhatsapp>()
            .WithMany()
            .HasForeignKey(x => x.OrigemImportacaoWhatsappId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<FaturaCartao>()
            .WithMany()
            .HasForeignKey(x => x.FaturaCartaoId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(x => x.TipoContaVinculada)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.HasIndex(x => x.ContaVinculadaId);
        builder.HasIndex(x => x.GrupoReembolsoId).HasFilter("\"GrupoReembolsoId\" IS NOT NULL");
        builder.HasIndex(x => x.GrupoPagadoresId).HasFilter("\"GrupoPagadoresId\" IS NOT NULL");
    }
}
