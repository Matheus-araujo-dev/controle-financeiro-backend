using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ControleFinanceiro.Infrastructure.Persistence.Configurations;

public sealed class ConfiguracaoNotificacaoConfiguration : IEntityTypeConfiguration<ConfiguracaoNotificacao>
{
    public void Configure(EntityTypeBuilder<ConfiguracaoNotificacao> builder)
    {
        // Nome atual da tabela no banco: a configuração não era aplicada (INT-21) e a tabela foi criada pela convenção.
        builder.ToTable("ConfiguracoesNotificacao");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.EmailDestinatario).HasMaxLength(200);
        builder.Property(x => x.HorariosEnvio).HasMaxLength(100).IsRequired()
            .HasDefaultValue(ConfiguracaoNotificacao.HorariosPadrao);
        builder.Property(x => x.FusoHorario).HasMaxLength(64).IsRequired()
            .HasDefaultValue(ConfiguracaoNotificacao.FusoPadrao);
        builder.Ignore(x => x.Horarios);

        builder.HasIndex(x => x.UsuarioId).IsUnique()
            .HasDatabaseName("IX_configuracoes_notificacao_usuario");

        builder.HasIndex(x => x.FamiliaId)
            .HasDatabaseName("IX_configuracoes_notificacao_familia");
    }
}
