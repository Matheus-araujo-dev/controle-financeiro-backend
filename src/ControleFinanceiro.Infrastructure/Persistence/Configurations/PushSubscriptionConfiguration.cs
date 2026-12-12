using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class PushSubscriptionConfiguration : IEntityTypeConfiguration<PushSubscription>
{
    public void Configure(EntityTypeBuilder<PushSubscription> builder)
    {
        // Nome atual da tabela no banco: a configuração não era aplicada (INT-21) e a tabela foi criada pela convenção.
        builder.ToTable("PushSubscriptions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Endpoint).HasMaxLength(2048).IsRequired();
        builder.Property(x => x.P256dh).HasMaxLength(512).IsRequired();
        builder.Property(x => x.Auth).HasMaxLength(256).IsRequired();

        builder.HasIndex(x => new { x.UsuarioId, x.Endpoint })
            .IsUnique()
            .HasDatabaseName("IX_push_subscriptions_usuario_endpoint");

        builder.HasIndex(x => x.FamiliaId)
            .HasDatabaseName("IX_push_subscriptions_familia");
    }
}
