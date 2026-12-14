using ControleFinanceiro.Domain.Conciliacao;
using FluentAssertions;

namespace ControleFinanceiro.Domain.Tests.Conciliacao;

public sealed class ImportacaoFaturaTests
{
    private static readonly DateTime Agora = new(2026, 4, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Validade = TimeSpan.FromMinutes(10);

    private static ImportacaoFatura Nova(Guid? cartaoId = null, Guid? faturaId = null)
    {
        var importacao = ImportacaoFatura.Criar(" fatura.pdf ", FormatoArquivo.Pdf, "ABC", 10, cartaoId, faturaId);
        importacao.DefinirArquivo("banco:1");
        return importacao;
    }

    [Fact]
    public void Criar_NasceNaFila_ENormalizaIdsVazios()
    {
        var importacao = Nova(Guid.Empty, Guid.Empty);

        importacao.Status.Should().Be(StatusImportacaoFatura.Processando);
        importacao.Etapa.Should().Be(ImportacaoFatura.Etapas.Fila);
        importacao.NomeArquivo.Should().Be("fatura.pdf");
        importacao.CartaoIdInformado.Should().BeNull();
        importacao.FaturaIdInformada.Should().BeNull();
        importacao.PodeSerAssumida(Agora, Validade).Should().BeTrue();
    }

    [Theory]
    [InlineData("", "hash", 10)]
    [InlineData("a.pdf", "", 10)]
    [InlineData("a.pdf", "hash", 0)]
    public void Criar_SemArquivo_Falha(string nome, string hash, long tamanho)
    {
        var criar = () => ImportacaoFatura.Criar(nome, FormatoArquivo.Pdf, hash, tamanho, null, null);
        criar.Should().Throw<ArgumentException>();
        var semChave = () => Nova().DefinirArquivo(" ");
        semChave.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Criar_NomeLongo_MantemOFinalComAExtensao()
    {
        var importacao = ImportacaoFatura.Criar(new string('a', 300) + ".pdf", FormatoArquivo.Pdf, "h", 1, null, null);
        importacao.NomeArquivo.Should().HaveLength(255).And.EndWith(".pdf");
    }

    [Fact]
    public void EmProcessamento_SoPodeSerAssumidaDeNovoDepoisDoPrazo()
    {
        var importacao = Nova();
        importacao.IniciarProcessamento(Agora);

        importacao.Tentativas.Should().Be(1);
        importacao.Etapa.Should().Be(ImportacaoFatura.Etapas.Leitura);
        importacao.PodeSerAssumida(Agora.AddMinutes(5), Validade).Should().BeFalse("outra instância ainda pode estar processando");
        importacao.PodeSerAssumida(Agora.AddMinutes(11), Validade).Should().BeTrue("o processamento foi interrompido");

        importacao.DefinirEtapa(ImportacaoFatura.Etapas.Sugestoes);
        importacao.Etapa.Should().Be(ImportacaoFatura.Etapas.Sugestoes);
        importacao.LiberarParaNovaTentativa();
        importacao.Etapa.Should().Be(ImportacaoFatura.Etapas.Fila);
        importacao.PodeSerAssumida(Agora, Validade).Should().BeTrue();
    }

    [Fact]
    public void Concluir_GuardaOResultado_ELiberaOArquivo()
    {
        var importacao = Nova();
        importacao.IniciarProcessamento(Agora);
        var (faturaId, sessaoId) = (Guid.NewGuid(), Guid.NewGuid());

        importacao.Concluir(faturaId, sessaoId, "{}");

        importacao.Status.Should().Be(StatusImportacaoFatura.Concluida);
        importacao.Etapa.Should().Be(ImportacaoFatura.Etapas.Concluida);
        (importacao.FaturaId, importacao.ConciliacaoId).Should().Be((faturaId, sessaoId));
        importacao.ChaveArquivo.Should().BeNull();
        importacao.ArquivoParaRemover.Should().Be("banco:1");
        importacao.PodeSerAssumida(Agora.AddDays(1), Validade).Should().BeFalse();
        // Estado final: nada mais muda a etapa nem volta para a fila.
        importacao.DefinirEtapa(ImportacaoFatura.Etapas.Leitura);
        importacao.LiberarParaNovaTentativa();
        importacao.Etapa.Should().Be(ImportacaoFatura.Etapas.Concluida);
        var iniciar = () => importacao.IniciarProcessamento(Agora);
        iniciar.Should().Throw<InvalidOperationException>();
        var semIds = () => Nova().Concluir(Guid.Empty, sessaoId, "{}");
        semIds.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Falhar_GuardaCodigoEMensagemLimitados_ELiberaOArquivo()
    {
        var importacao = Nova();
        importacao.Falhar(new string('C', 100), new string('m', 2000));

        importacao.Status.Should().Be(StatusImportacaoFatura.Falhou);
        importacao.ErroCodigo.Should().HaveLength(60);
        importacao.ErroMensagem.Should().HaveLength(1000);
        importacao.ArquivoParaRemover.Should().Be("banco:1");
        var retomar = () => importacao.Retomar(Guid.NewGuid());
        retomar.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void AguardandoCartao_MantemOArquivo_ERetomaComOCartaoEscolhido()
    {
        var importacao = Nova();
        importacao.IniciarProcessamento(Agora);
        importacao.AguardarCartao("{\"ambiguidade\":{}}");

        importacao.Status.Should().Be(StatusImportacaoFatura.AguardandoCartao);
        importacao.ChaveArquivo.Should().Be("banco:1");
        importacao.ArquivoParaRemover.Should().BeNull();
        importacao.ResultadoJson.Should().NotBeNull();

        var cartaoId = Guid.NewGuid();
        importacao.Retomar(cartaoId);

        importacao.Status.Should().Be(StatusImportacaoFatura.Processando);
        importacao.Etapa.Should().Be(ImportacaoFatura.Etapas.Fila);
        importacao.CartaoIdInformado.Should().Be(cartaoId);
        importacao.Tentativas.Should().Be(0);
        importacao.ResultadoJson.Should().BeNull();
        importacao.PodeSerAssumida(Agora, Validade).Should().BeTrue();
    }

    [Fact]
    public void AguardandoSenha_GuardaOCodigo_ERetomaSemTrocarOCartao()
    {
        var cartaoId = Guid.NewGuid();
        var importacao = Nova(cartaoId);
        importacao.IniciarProcessamento(Agora);
        importacao.AguardarSenha("PDF_SENHA_OBRIGATORIA", "Informe a senha.");

        importacao.Status.Should().Be(StatusImportacaoFatura.AguardandoSenha);
        importacao.ErroCodigo.Should().Be("PDF_SENHA_OBRIGATORIA");
        importacao.ChaveArquivo.Should().NotBeNull();

        importacao.Retomar(null);

        importacao.CartaoIdInformado.Should().Be(cartaoId);
        importacao.ErroCodigo.Should().BeNull();
        importacao.ErroMensagem.Should().BeNull();
    }
}
