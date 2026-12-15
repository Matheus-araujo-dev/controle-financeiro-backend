using ControleFinanceiro.Domain.Cadastros.Pessoas;
using FluentAssertions;
using Xunit;

namespace ControleFinanceiro.Domain.Tests.Cadastros;

public sealed class PessoaStatusTests
{
    private static Pessoa Cadastrada(bool ativo = true) =>
        Pessoa.Criar("Fornecedor", TipoPessoa.Juridica, null, null, null, null, [], ativo);

    [Fact]
    public void Criar_AtivaECadastrada_InativaEArquivada()
    {
        Cadastrada().Status.Should().Be(StatusPessoa.Cadastrada);
        var inativa = Cadastrada(ativo: false);
        inativa.Status.Should().Be(StatusPessoa.Arquivada);
        inativa.Ativo.Should().BeFalse();
    }

    [Fact]
    public void CriarAvulsa_FicaAtivaEAvulsa_PromoverViraCadastradaELimpaDispensa()
    {
        var avulsa = Pessoa.CriarAvulsa("Padaria", TipoPessoa.Juridica, ehPagador: false, ehRecebedor: true);
        avulsa.Status.Should().Be(StatusPessoa.Avulsa);
        avulsa.EhAvulsa.Should().BeTrue();
        avulsa.Ativo.Should().BeTrue();

        avulsa.DispensarSugestaoPromocao(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 3);
        avulsa.SugestaoPromocaoDispensadaEmUtc.Should().NotBeNull();
        avulsa.ContasNaDispensaSugestao.Should().Be(3);

        avulsa.Promover();
        avulsa.Status.Should().Be(StatusPessoa.Cadastrada);
        avulsa.SugestaoPromocaoDispensadaEmUtc.Should().BeNull();
        avulsa.ContasNaDispensaSugestao.Should().BeNull();
    }

    [Fact]
    public void Inativar_Arquiva_AtivarVoltaCadastrada_AvulsaAtivadaContinuaAvulsa()
    {
        var pessoa = Cadastrada();
        pessoa.Inativar();
        pessoa.Status.Should().Be(StatusPessoa.Arquivada);
        pessoa.Ativar();
        pessoa.Status.Should().Be(StatusPessoa.Cadastrada);

        var avulsa = Pessoa.CriarAvulsa("X", TipoPessoa.Fisica, true, false);
        avulsa.Ativar();
        avulsa.Status.Should().Be(StatusPessoa.Avulsa);

        avulsa.Inativar();
        var promover = () => avulsa.Promover();
        promover.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void GarantirPapelAvulsa_SoAlteraAvulsa()
    {
        var avulsa = Pessoa.CriarAvulsa("X", TipoPessoa.Fisica, ehPagador: true, ehRecebedor: false);
        avulsa.GarantirPapelAvulsa(false, true);
        avulsa.EhRecebedor.Should().BeTrue();

        var cadastrada = Pessoa.Criar("Y", TipoPessoa.Fisica, null, null, null, null, [], true, ehPagador: true, ehRecebedor: false);
        cadastrada.GarantirPapelAvulsa(false, true);
        cadastrada.EhRecebedor.Should().BeFalse();
    }

    [Theory]
    [InlineData("Padaria do Zé", "padaria do ze")]
    [InlineData("  PADARIA   do   ZE ", "padaria do ze")]
    [InlineData("Açougue São João", "acougue sao joao")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void NormalizarNome_IgnoraCaixaAcentosEEspacos(string? nome, string esperado) =>
        Pessoa.NormalizarNome(nome).Should().Be(esperado);
}
