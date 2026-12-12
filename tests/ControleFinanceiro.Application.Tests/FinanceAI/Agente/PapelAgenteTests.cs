using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Domain.Identidade;
using FluentAssertions;

namespace ControleFinanceiro.Application.Tests.FinanceAI.Agente;

public sealed class PapelAgenteTests
{
    [Theory]
    [InlineData("Administrador", PapelFamilia.Administrador)]
    [InlineData("visualizador", PapelFamilia.Visualizador)]
    [InlineData("Agente", PapelFamilia.Membro)]
    [InlineData("7", PapelFamilia.Membro)]
    [InlineData(null, PapelFamilia.Membro)]
    public void PapelDaCredencial_UsaOPapelGravadoNaChaveEAgenteComoMembro(string? papel, PapelFamilia esperado)
    {
        // SEG-14: o mesmo papel vale no chat, no WhatsApp e no MCP.
        PapelAgente.PapelDaCredencial(papel).Should().Be(esperado);
    }
}
