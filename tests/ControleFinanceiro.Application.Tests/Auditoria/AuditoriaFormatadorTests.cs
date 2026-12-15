using ControleFinanceiro.Application.Auditoria;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.SharedKernel.Common;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.Auditoria;

public sealed class AuditoriaFormatadorTests
{
    private static readonly Guid PessoaId = Guid.NewGuid();
    private static readonly Guid CategoriaId = Guid.NewGuid();
    private static readonly Guid UsuarioId = Guid.NewGuid();

    private static AuditEntryDto Entrada(string entidade, string action, string? antes, string? depois, string executedBy = "system", string? origem = null) =>
        new(Guid.NewGuid(), entidade, Guid.NewGuid(), action, executedBy, new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc), antes, depois, origem);

    private static NomesAuditoria Nomes(Dictionary<string, string>? autores = null) => new(
        autores ?? [],
        new Dictionary<(TipoReferenciaAuditoria, Guid), string>
        {
            [(TipoReferenciaAuditoria.Pessoa, PessoaId)] = "Mercado Bom",
            [(TipoReferenciaAuditoria.ContaGerencial, CategoriaId)] = "Alimentação"
        },
        new Dictionary<(string, Guid), string>());

    [Fact]
    public void Edicao_DeReferencia_MostraNomeAntesEDepois()
    {
        var outra = Guid.NewGuid();
        var entrada = Entrada("ContaPagar", "Updated",
            $$"""{"RecebedorId":"{{outra}}","ValorOriginal":10.5}""",
            $$"""{"RecebedorId":"{{PessoaId}}","ValorOriginal":20}""");

        var resultado = AuditoriaFormatador.Mapear(entrada, Nomes());

        resultado.Alteracoes.Should().Contain(a => a.Campo == "Recebedor" && a.Antes == AuditoriaFormatador.ReferenciaRemovida && a.Depois == "Mercado Bom");
        resultado.Alteracoes.Should().Contain(a => a.Campo == "Valor original" && a.Depois == 20m.ToString("C2", new System.Globalization.CultureInfo("pt-BR")));
        resultado.TipoEntidade.Should().Be("contas-pagar");
        resultado.EntidadeExcluida.Should().BeTrue();
    }

    [Fact]
    public void Recorrencia_DiffDoModeloECodigosPorCompetencia()
    {
        var antes = """{"TemplateJson":"{\"Descricao\":\"Aluguel\",\"ValorOriginal\":1000,\"Rateios\":[]}","CodigosPagamentoJson":null}""";
        var depois = $$"""{"TemplateJson":"{\"Descricao\":\"Aluguel novo\",\"ValorOriginal\":1000,\"Rateios\":[{\"ContaGerencialId\":\"{{CategoriaId}}\",\"Valor\":1000}]}","CodigosPagamentoJson":"{\"2026-04\":\"123\"}"}""";

        var resultado = AuditoriaFormatador.Mapear(Entrada("RegraRecorrencia", "Updated", antes, depois), Nomes());

        resultado.Alteracoes.Should().Contain(a => a.Campo == "Modelo · Descrição" && a.Antes == "Aluguel" && a.Depois == "Aluguel novo");
        resultado.Alteracoes.Should().Contain(a => a.Campo == "Modelo · Categorias" && a.Depois!.StartsWith("Alimentação"));
        resultado.Alteracoes.Should().Contain(a => a.Campo == "Código de pagamento (04/2026)" && a.Antes == null && a.Depois == "123");
        resultado.Alteracoes.Should().NotContain(a => a.Campo == "Modelo · Valor original");
    }

    [Fact]
    public void Enum_Data_Bool_EDadoProtegido_SaoFormatados()
    {
        var antes = """{"Nome":"[REDACTED]","TipoPessoa":1,"Ativo":true}""";
        var depois = """{"Nome":"[REDACTED]","TipoPessoa":2,"Ativo":false}""";

        var resultado = AuditoriaFormatador.Mapear(Entrada("Pessoa", "Updated", antes, depois), Nomes());

        resultado.Acao.Should().Be("Inativação");
        resultado.Alteracoes.Should().Contain(a => a.Campo == "Nome" && a.Depois == "alterado " + AuditoriaFormatador.DadoProtegido);
        resultado.Alteracoes.Should().Contain(a => a.Campo == "Ativo" && a.Antes == "Sim" && a.Depois == "Não");
        resultado.Alteracoes.Single(a => a.Campo == "Tipo de pessoa").Depois.Should().NotMatchRegex("^[0-9]+$");
    }

    [Fact]
    public void Datas_SaoFormatadasEmPtBr()
    {
        var resultado = AuditoriaFormatador.Mapear(
            Entrada("Transferencia", "Created", null, """{"DataTransferencia":"2026-03-05","Cancelada":false}"""), Nomes());
        resultado.Alteracoes.Should().Contain(a => a.Campo == "Data" && a.Depois == "05/03/2026");
        resultado.Acao.Should().Be("Criação");
    }

    [Theory]
    [InlineData(null, "2026-03-10T12:00:00Z", "Envio à lixeira")]
    [InlineData("2026-03-10T12:00:00Z", null, "Restauração")]
    public void Lixeira_InfereAcao(string? antes, string? depois, string esperado)
    {
        static string Json(string? v) => v is null ? "{\"ExcluidoEmUtc\":null}" : $"{{\"ExcluidoEmUtc\":\"{v}\"}}";
        AuditoriaFormatador.Mapear(Entrada("ContaPagar", "Updated", Json(antes), Json(depois)), Nomes()).Acao.Should().Be(esperado);
    }

    [Theory]
    [InlineData(OrigemAuditoria.Recorrencia, "Recorrência automática")]
    [InlineData(OrigemAuditoria.ImportacaoFatura, "Importação de fatura")]
    [InlineData(OrigemAuditoria.ImportacaoWhatsapp, "Importação do WhatsApp")]
    [InlineData(OrigemAuditoria.Sistema, "Sistema")]
    public void AutorSistema_UsaAOrigem(string origem, string esperado)
    {
        var resultado = AuditoriaFormatador.Mapear(Entrada("ContaPagar", "Created", null, "{}", origem: origem), Nomes());
        resultado.RealizadoPor.Should().Be(esperado);
    }

    [Fact]
    public void AutorResolvido_PeloNome_ESemNomeNuncaMostraGuid()
    {
        var conhecido = Entrada("Cartao", "Created", null, "{}", UsuarioId.ToString(), OrigemAuditoria.Mcp);
        AuditoriaFormatador.Mapear(conhecido, Nomes(new() { [UsuarioId.ToString()] = "Ana" })).RealizadoPor.Should().Be("Ana");
        AuditoriaFormatador.Mapear(conhecido, Nomes()).RealizadoPor.Should().Be("Usuário removido");
        AuditoriaFormatador.Mapear(conhecido, Nomes()).OrigemRotulo.Should().Be("MCP");
    }

    [Fact]
    public void SemOrigemGravada_RegraRecorrencia_ViraRecorrenciaAutomatica()
    {
        var entrada = Entrada("ContaPagar", "Created", null, $$"""{"RegraRecorrenciaId":"{{Guid.NewGuid()}}"}""");
        var resultado = AuditoriaFormatador.Mapear(entrada, Nomes());
        resultado.RealizadoPor.Should().Be("Recorrência automática");
        resultado.OrigemRotulo.Should().Be("Sistema");
        resultado.RegraRecorrenciaId.Should().NotBeNull();
    }

    [Theory]
    [InlineData("/api/v1/mcp", true, true, OrigemAuditoria.Mcp)]
    [InlineData("/api/v1/agente/perguntar", true, false, OrigemAuditoria.Assistente)]
    [InlineData("/api/v1/agente/whatsapp/mensagem", false, false, OrigemAuditoria.ImportacaoWhatsapp)]
    [InlineData("/api/v1/importacoes-whatsapp/123/confirmar", true, false, OrigemAuditoria.ImportacaoWhatsapp)]
    [InlineData("/api/v1/faturas/importacoes", true, false, OrigemAuditoria.ImportacaoFatura)]
    [InlineData("/api/v1/pessoas", true, true, OrigemAuditoria.Integracao)]
    [InlineData("/api/v1/pessoas", true, false, OrigemAuditoria.Tela)]
    [InlineData("/api/v1/pessoas", false, false, OrigemAuditoria.Sistema)]
    public void OrigemDaRequisicao_PeloCaminhoEAutenticacao(string caminho, bool autenticado, bool apiKey, string esperado) =>
        OrigemAuditoria.DaRequisicao(caminho, autenticado, apiKey).Should().Be(esperado);

    [Fact]
    public void ForaDeRequisicao_SemCanal() => OrigemAuditoria.DaRequisicao(null, false, false).Should().BeNull();

    [Fact]
    public void Catalogo_CobreAsEntidadesComTelaEMcp()
    {
        CatalogoAuditoria.Tipos.Select(t => t.EntityName).Should().BeEquivalentTo(
            "ContaPagar", "ContaReceber", "Transferencia", "Pessoa", "ContaGerencial", "RegraRecorrencia",
            "FaturaCartao", "Cartao", "ContaBancaria", "FormaPagamento");
        CatalogoAuditoria.ObterPorSlug("CARTOES")!.EntityName.Should().Be("Cartao");
        CatalogoAuditoria.ObterPorSlug("x").Should().BeNull();
        AuditoriaFormatador.Humanizar("PixCopiaECola").Should().Be("Pix copia e cola");
    }
}
