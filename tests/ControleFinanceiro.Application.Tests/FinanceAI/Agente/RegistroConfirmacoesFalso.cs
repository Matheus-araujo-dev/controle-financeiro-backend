using System.Security.Cryptography;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Tools;

namespace ControleFinanceiro.Application.Tests.FinanceAI.Agente;

/// <summary>Registro em memória com a mesma semântica do <see cref="RegistroConfirmacoes"/>.</summary>
internal sealed class RegistroConfirmacoesFalso : IRegistroConfirmacoes
{
    private readonly Dictionary<string, (string Ferramenta, Guid FamiliaId, Guid UsuarioId, string Impressao, Guid TurnoId, bool Consumida)> _codigos = [];

    public Task<string> EmitirAsync(string ferramenta, ToolContext contexto, string impressao, CancellationToken cancellationToken)
    {
        var codigo = "cf-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
        _codigos[codigo] = (ferramenta, contexto.FamiliaId, contexto.UsuarioId, impressao, contexto.TurnoId, false);
        return Task.FromResult(codigo);
    }

    public Task<SituacaoConfirmacao> ConsumirAsync(string codigo, string ferramenta, ToolContext contexto, string impressao, CancellationToken cancellationToken)
    {
        var chave = codigo.Trim().ToLowerInvariant();
        if (!_codigos.TryGetValue(chave, out var r) || r.Ferramenta != ferramenta || r.FamiliaId != contexto.FamiliaId
            || r.UsuarioId != contexto.UsuarioId || r.Impressao != impressao)
            return Task.FromResult(SituacaoConfirmacao.NaoConfere);
        if (r.Consumida)
            return Task.FromResult(SituacaoConfirmacao.JaUtilizada);
        if (r.TurnoId == contexto.TurnoId)
            return Task.FromResult(SituacaoConfirmacao.MesmoTurno);

        _codigos[chave] = r with { Consumida = true };
        return Task.FromResult(SituacaoConfirmacao.Confirmada);
    }
}
