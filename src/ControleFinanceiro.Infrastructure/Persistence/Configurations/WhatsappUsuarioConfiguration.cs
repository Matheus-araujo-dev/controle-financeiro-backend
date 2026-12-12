using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class WhatsappUsuarioConfiguration : IEntityTypeConfiguration<WhatsappUsuario>
{
    public void Configure(EntityTypeBuilder<WhatsappUsuario> builder)
    {
        builder.ToTable("whatsapp_usuarios");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Telefone).HasMaxLength(20).IsRequired();
        builder.HasIndex(x => x.Telefone);
        // Um número só pode estar ativo em uma conta: a mensagem recebida é roteada por ele.
        builder.HasIndex(x => x.Telefone, "IX_whatsapp_usuarios_Telefone_ativo")
            .IsUnique()
            .HasFilter("\"Ativo\"");

        builder.Property(x => x.Ativo).IsRequired();
        builder.Property(x => x.VerificadoEm);
        builder.Property(x => x.CodigoVerificacaoHash).HasMaxLength(64);
        builder.Property(x => x.CodigoExpiraEm);
        builder.Property(x => x.CodigoEnviadoEm);
        builder.Property(x => x.TentativasCodigo).IsRequired().HasDefaultValue(0);

        builder.HasOne<ControleFinanceiro.Domain.Identidade.Usuario>()
            .WithMany()
            .HasForeignKey(x => x.UsuarioId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
