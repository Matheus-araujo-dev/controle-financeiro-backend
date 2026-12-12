using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class WhatsappMensagemRecebidaConfiguration : IEntityTypeConfiguration<WhatsappMensagemRecebida>
{
    public void Configure(EntityTypeBuilder<WhatsappMensagemRecebida> builder)
    {
        builder.ToTable("whatsapp_mensagens_recebidas");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ExternalMessageId)
            .HasMaxLength(WhatsappMensagemRecebida.TamanhoMaximoId)
            .IsRequired();

        // Global: o id vem do WhatsApp e identifica a entrega, seja qual for a família.
        builder.HasIndex(x => x.ExternalMessageId).IsUnique();
    }
}
