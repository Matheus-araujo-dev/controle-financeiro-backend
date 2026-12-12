using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace ControleFinanceiro.Infrastructure.Tests.Persistence;

/// <summary>
/// INT-21: seis <c>IEntityTypeConfiguration</c> existiam mas nunca eram aplicadas, e os índices
/// únicos de deduplicação de alertas não existiam no banco.
/// </summary>
public sealed class ConfiguracoesEfAplicadasTests
{
    private static AppDbContext CriarContexto() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=test;Username=postgres;Password=postgres")
            .Options);

    public static TheoryData<Type> TodasAsConfiguracoes()
    {
        var dados = new TheoryData<Type>();
        foreach (var tipo in typeof(AppDbContext).Assembly.GetTypes()
                     .Where(t => t is { IsClass: true, IsAbstract: false } && EntidadeConfigurada(t) is not null)
                     .OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            dados.Add(tipo);
        }

        return dados;
    }

    private static Type? EntidadeConfigurada(Type configuracao) =>
        configuracao.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEntityTypeConfiguration<>))
            ?.GenericTypeArguments[0];

    [Theory]
    [MemberData(nameof(TodasAsConfiguracoes))]
    public void TodaConfiguracaoDoAssembly_DeveEstarRefletidaNoModelo(Type configuracao)
    {
        var entidade = EntidadeConfigurada(configuracao)!;

        // Aplica a configuração isolada, sem convenções, para saber o que ela declara.
        var isolado = new ModelBuilder(new ConventionSet());
        typeof(ModelBuilder).GetMethods()
            .Single(m => m.Name == nameof(ModelBuilder.ApplyConfiguration)
                         && m.GetParameters()[0].ParameterType.GetGenericTypeDefinition() == typeof(IEntityTypeConfiguration<>))
            .MakeGenericMethod(entidade)
            .Invoke(isolado, [Activator.CreateInstance(configuracao)]);
        var declarado = isolado.Model.FindEntityType(entidade)!;

        using var contexto = CriarContexto();
        var real = contexto.Model.FindEntityType(entidade);
        real.Should().NotBeNull($"{entidade.Name} precisa estar no modelo");

        var tabelaDeclarada = declarado.FindAnnotation(RelationalAnnotationNames.TableName)?.Value as string;
        if (tabelaDeclarada is not null)
        {
            real!.GetTableName().Should().Be(tabelaDeclarada, $"{configuracao.Name} define a tabela");
        }

        foreach (var indice in declarado.GetIndexes())
        {
            var colunas = indice.Properties.Select(p => p.Name).ToArray();
            real!.GetIndexes().Should().Contain(
                i => i.Properties.Select(p => p.Name).SequenceEqual(colunas) && i.IsUnique == indice.IsUnique,
                $"{configuracao.Name} declara o índice ({string.Join(", ", colunas)})");
        }
    }

    [Fact]
    public void AlertasEnviados_DevemTerIndiceUnicoDeDeduplicacao()
    {
        using var contexto = CriarContexto();

        contexto.Model.FindEntityType(typeof(AlertaDigitalEnviado))!.GetIndexes()
            .Should().Contain(i => i.IsUnique && i.GetDatabaseName() == "IX_alertas_digitais_enviados_dedup");
        contexto.Model.FindEntityType(typeof(AlertaWhatsappEnviado))!.GetIndexes()
            .Should().Contain(i => i.IsUnique && i.GetDatabaseName() == "IX_whatsapp_alertas_enviados_dedup");
        contexto.Model.FindEntityType(typeof(ConfiguracaoNotificacao))!.GetIndexes()
            .Should().Contain(i => i.IsUnique && i.Properties.Single().Name == nameof(ConfiguracaoNotificacao.UsuarioId));
        contexto.Model.FindEntityType(typeof(PushSubscription))!.GetIndexes()
            .Should().Contain(i => i.IsUnique && i.Properties.Select(p => p.Name)
                .SequenceEqual(new[] { nameof(PushSubscription.UsuarioId), nameof(PushSubscription.Endpoint) }));
    }
}
