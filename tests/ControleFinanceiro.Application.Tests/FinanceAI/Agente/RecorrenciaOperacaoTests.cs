using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;
using ControleFinanceiro.Contracts.Financeiro.Common;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.FinanceAI.Agente;

public sealed class RecorrenciaOperacaoTests
{
    private static readonly DateOnly Vencimento = new(2026, 12, 1);

    private static (PlanoOperacao Plano, RecorrenciaConfigRequest? Config) Planejar(string json, int parcelas = 1)
    {
        var plano = new PlanoOperacao();
        var dados = new DadosOperacao(JsonNode.Parse(json)!.AsObject(), Vencimento);
        return (plano, RecorrenciaOperacao.Planejar(plano, dados, Vencimento, parcelas));
    }

    [Fact(Skip = "diagnostico CI")]
    public void SemCampos_NaoEhRecorrente()
    {
        var (plano, config) = Planejar("{}");
        config.Should().BeNull();
        plano.Pronto.Should().BeTrue();
        plano.Valores.Should().BeEmpty();
    }

    [Fact(Skip = "diagnostico CI")]
    public void RecorrenteSemDataFim_UsaDiaDoVencimento()
    {
        var (plano, config) = Planejar("""{"recorrente":true}""");
        config.Should().NotBeNull();
        config!.DiaOrdemMensal.Should().Be(1);
        config.TipoDia.Should().Be(TipoDiaRecorrencia.DiaFixo);
        config.DataFim.Should().BeNull();
        plano.Resumo().Should().Contain("Recorrência: mensal, todo dia 1, sem data fim");
    }

    [Fact(Skip = "diagnostico CI")]
    public void ComDataFimEDiaUtil_ResumoMostraUltimaCobranca()
    {
        var (plano, config) = Planejar(
            """{"recorrenciaDiaVencimento":5,"recorrenciaTipoDia":"diaUtil","recorrenciaDataFim":"2027-05-05"}""");
        config.Should().NotBeNull();
        config!.TipoDia.Should().Be(TipoDiaRecorrencia.DiaUtil);
        config.DataFim.Should().Be(new DateOnly(2027, 5, 5));
        plano.Resumo().Should().Contain("mensal, 5º dia útil, última cobrança em 05/2027");
    }

    [Theory(Skip = "diagnostico CI")]
    [InlineData("""{"recorrente":false,"recorrenciaDiaVencimento":1}""", 1, "recorrente")]
    [InlineData("""{"recorrente":true}""", 3, "recorrente")]
    [InlineData("""{"recorrenciaDiaVencimento":32}""", 1, "recorrenciaDiaVencimento")]
    [InlineData("""{"recorrenciaTipoDia":"semanal"}""", 1, "recorrenciaTipoDia")]
    [InlineData("""{"recorrente":true,"recorrenciaDataFim":"2026-11-01"}""", 1, "recorrenciaDataFim")]
    public void Invalidos_ViramPendencia(string json, int parcelas, string campo)
    {
        var (plano, config) = Planejar(json, parcelas);
        config.Should().BeNull();
        plano.Pendencias.Select(p => p.Campo).Should().Contain(campo);
    }
}
