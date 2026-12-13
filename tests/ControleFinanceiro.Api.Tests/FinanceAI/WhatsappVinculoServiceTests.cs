using ControleFinanceiro.Api.Tests.Infrastructure;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ControleFinanceiro.Api.Tests.FinanceAI;

/// <summary>
/// SEG-04: o número de WhatsApp é de quem prova que o tem. Cadastrar o número
/// de outra pessoa não desvia as mensagens dela, e um número só fica ativo em
/// uma conta.
/// </summary>
public sealed class WhatsappVinculoServiceTests : IAsyncLifetime
{
    private const string Numero = "5531999998888";

    private readonly WhatsappOutboundFalso _bridge = new();
    private readonly CustomWebApplicationFactory _factory;

    public WhatsappVinculoServiceTests()
    {
        _factory = new CustomWebApplicationFactory(services =>
        {
            services.RemoveAll<IWhatsappOutboundService>();
            services.AddSingleton<IWhatsappOutboundService>(_bridge);
        });
    }

    public Task InitializeAsync() => _factory.InitializeAsync();

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private sealed record Conta(Guid FamiliaId, Guid UsuarioId, string Email);

    private async Task<Conta> CriarContaAsync(string nome)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var usuario = Usuario.Criar($"sub-{nome}", $"{nome}@test.local", nome, null);
        db.Usuarios.Add(usuario);
        await db.SaveChangesAsync();
        return new Conta(Guid.NewGuid(), usuario.Id, usuario.Email);
    }

    private async Task<WhatsappUsuario> SolicitarAsync(Conta conta, string telefone = Numero)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IAppDbContext>().DefinirWorkspaceCorrente(conta.FamiliaId);
        return await scope.ServiceProvider.GetRequiredService<IWhatsappVinculoService>()
            .SolicitarAsync(conta.FamiliaId, conta.UsuarioId, telefone, conta.Email, CancellationToken.None);
    }

    private async Task<string?> ConfirmarAsync(string telefone, string texto)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IWhatsappVinculoService>()
            .TentarConfirmarAsync(telefone, texto, CancellationToken.None);
    }

    /// <summary>Vínculo ativo gravado antes da verificação existir (cadastro antigo).</summary>
    private async Task SemearAtivoAsync(Conta conta, string telefone = Numero)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.DefinirWorkspaceCorrente(conta.FamiliaId);
        var wup = WhatsappUsuario.Criar(conta.FamiliaId, conta.UsuarioId, telefone);
        wup.Verificar(DateTimeOffset.UtcNow.AddDays(-30));
        db.WhatsappUsuarios.Add(wup);
        await db.SaveChangesAsync();
    }

    private async Task<List<WhatsappUsuario>> VinculosAsync(string telefone = Numero)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().WhatsappUsuarios
            .IgnoreQueryFilters().AsNoTracking().Where(w => w.Telefone == telefone).ToListAsync();
    }

    private async Task<Guid?> FamiliaQueRecebeAsync(string telefone = Numero)
    {
        // Mesma consulta do roteamento da mensagem recebida.
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().WhatsappUsuarios
            .IgnoreQueryFilters().AsNoTracking()
            .Where(w => w.Telefone == telefone && w.Ativo)
            .Select(w => (Guid?)w.FamiliaId)
            .SingleOrDefaultAsync();
    }

    [Fact]
    public async Task CadastrarNumeroQueJaEDeOutraConta_NaoDesviaAsMensagens()
    {
        var vitima = await CriarContaAsync("vitima");
        var atacante = await CriarContaAsync("atacante");
        await SemearAtivoAsync(vitima);

        var doAtacante = await SolicitarAsync(atacante);

        doAtacante.Ativo.Should().BeFalse();
        (await FamiliaQueRecebeAsync()).Should().Be(vitima.FamiliaId);
        // O código vai para o número (que é da vítima), identificando a conta que pediu.
        _bridge.Enviadas.Should().ContainSingle().Which.Texto.Should().Contain("a***@test.local");
    }

    [Fact]
    public async Task CadastrarNumeroDeQuemAindaNaoTemVinculo_NaoRecebeAsMensagensDele()
    {
        var atacante = await CriarContaAsync("atacante");

        await SolicitarAsync(atacante);

        (await FamiliaQueRecebeAsync()).Should().BeNull("sem o código devolvido pelo dono do número não há vínculo ativo");
    }

    [Fact]
    public async Task QuemConfirmaAPosse_FicaComONumero_EOVinculoAntigoDeOutraContaSai()
    {
        var antigo = await CriarContaAsync("antigo");
        var dono = await CriarContaAsync("dono");
        await SemearAtivoAsync(antigo);
        await SolicitarAsync(dono);

        var resposta = await ConfirmarAsync(Numero, _bridge.UltimoCodigo(Numero));

        resposta.Should().Be(WhatsappVinculoService.RespostaConfirmado);
        (await FamiliaQueRecebeAsync()).Should().Be(dono.FamiliaId);
        (await VinculosAsync()).Should().ContainSingle(w => w.Ativo);
    }

    [Fact]
    public async Task DoisPedidosPendentesParaOMesmoNumero_SoOCodigoRespondidoAtiva()
    {
        var a = await CriarContaAsync("a");
        var b = await CriarContaAsync("b");
        await SolicitarAsync(a);
        var codigoDeA = _bridge.UltimoCodigo(Numero);
        await SolicitarAsync(b);

        await ConfirmarAsync(Numero, $"Confirmar {codigoDeA}");

        (await FamiliaQueRecebeAsync()).Should().Be(a.FamiliaId);
    }

    [Theory]
    [InlineData("gastei 123456 no mercado")]
    [InlineData("oi")]
    [InlineData("12345")]
    [InlineData("1234567")]
    public async Task MensagemQueNaoEUmCodigo_SegueParaOFluxoNormal(string texto)
    {
        var conta = await CriarContaAsync("conta");
        await SolicitarAsync(conta);

        (await ConfirmarAsync(Numero, texto)).Should().BeNull();
        (await VinculosAsync()).Single().TentativasCodigo.Should().Be(0);
    }

    [Fact]
    public async Task CodigoDeSeisDigitos_SemPedidoPendente_SegueParaOFluxoNormal()
    {
        var conta = await CriarContaAsync("conta");
        await SemearAtivoAsync(conta);

        (await ConfirmarAsync(Numero, "123456")).Should().BeNull();
    }

    [Fact]
    public async Task Banco_NaoAceitaDoisVinculosAtivosParaOMesmoNumero()
    {
        var a = await CriarContaAsync("a");
        var b = await CriarContaAsync("b");
        await SemearAtivoAsync(a);

        var acao = () => SemearAtivoAsync(b);

        await acao.Should().ThrowAsync<DbUpdateException>();
    }

    // R2-BE-39: várias contas não fazem a ponte mandar códigos em série para o mesmo número.
    [Fact]
    public async Task MuitasContasPedindoCodigoParaOMesmoNumero_AlemDoTetoERecusado()
    {
        for (var i = 0; i < WhatsappVinculoService.MaximoCodigosPorNumeroNoIntervalo; i++)
            await SolicitarAsync(await CriarContaAsync($"conta{i}"));
        var excedente = await CriarContaAsync("excedente");

        var acao = () => SolicitarAsync(excedente);

        await acao.Should().ThrowAsync<ControleFinanceiro.Application.Common.Exceptions.ApplicationValidationException>();
        _bridge.Enviadas.Should().HaveCount(WhatsappVinculoService.MaximoCodigosPorNumeroNoIntervalo);
    }

    [Fact]
    public async Task Banco_AceitaOMesmoNumeroInativoEmVariasContas()
    {
        var a = await CriarContaAsync("a");
        var b = await CriarContaAsync("b");

        await SolicitarAsync(a);
        await SolicitarAsync(b);

        (await VinculosAsync()).Should().HaveCount(2).And.OnlyContain(w => !w.Ativo);
    }
}
