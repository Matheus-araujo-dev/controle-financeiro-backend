using System.Security.Cryptography;
using System.Text;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

public enum SituacaoConfirmacao
{
    /// <summary>Código válido, agora consumido: a escrita pode ser executada uma única vez.</summary>
    Confirmada,

    /// <summary>Código desconhecido, de outra ferramenta/família/usuário ou com dados diferentes.</summary>
    NaoConfere,

    /// <summary>Emitido no mesmo turno: o modelo tentou se autoconfirmar sem o "sim" do usuário.</summary>
    MesmoTurno,

    Expirada,

    /// <summary>Já usado: repetir a chamada duplicaria o lançamento.</summary>
    JaUtilizada
}

/// <summary>Confirmações de escrita do agente guardadas no servidor (SEG-12).</summary>
public interface IRegistroConfirmacoes
{
    /// <summary>Emite um código aleatório para a escrita descrita por <paramref name="impressao"/>.</summary>
    Task<string> EmitirAsync(string ferramenta, ToolContext contexto, string impressao, CancellationToken cancellationToken);

    /// <summary>Confere e, se válido, consome o código de forma atômica.</summary>
    Task<SituacaoConfirmacao> ConsumirAsync(string codigo, string ferramenta, ToolContext contexto, string impressao, CancellationToken cancellationToken);
}

public sealed class RegistroConfirmacoes(IAppDbContext db, IClock clock) : IRegistroConfirmacoes
{
    public async Task<string> EmitirAsync(string ferramenta, ToolContext contexto, string impressao, CancellationToken cancellationToken)
    {
        var codigo = GerarCodigo();
        var confirmacao = ConfirmacaoAgente.Emitir(
            contexto.FamiliaId, contexto.UsuarioId, ferramenta, Hash(codigo), impressao, contexto.TurnoId, clock.UtcNow);

        db.ConfirmacoesAgente.Add(confirmacao);
        await db.SaveChangesAsync(cancellationToken);
        db.LimparChangeTracker();
        return codigo;
    }

    public async Task<SituacaoConfirmacao> ConsumirAsync(
        string codigo, string ferramenta, ToolContext contexto, string impressao, CancellationToken cancellationToken)
    {
        var codigoHash = Hash(codigo.Trim().ToLowerInvariant());
        var registro = await db.ConfirmacoesAgente.AsNoTracking()
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.CodigoHash == codigoHash
                && c.FamiliaId == contexto.FamiliaId
                && c.UsuarioId == contexto.UsuarioId
                && c.Ferramenta == ferramenta, cancellationToken);

        if (registro is null || registro.Impressao != impressao)
            return SituacaoConfirmacao.NaoConfere;
        if (registro.ConsumidaEmUtc is not null)
            return SituacaoConfirmacao.JaUtilizada;

        var agora = clock.UtcNow;
        if (registro.ExpiraEmUtc <= agora)
            return SituacaoConfirmacao.Expirada;
        if (registro.TurnoId == contexto.TurnoId)
            return SituacaoConfirmacao.MesmoTurno;
        // R2-BE-34: canais sem turno do usuário (MCP) exigem um intervalo desde a emissão.
        if (agora - (registro.ExpiraEmUtc - ConfirmacaoAgente.Validade) < contexto.EsperaMinimaConfirmacao)
            return SituacaoConfirmacao.MesmoTurno;

        // Duas confirmações simultâneas (ex.: reenvio do cliente MCP): só uma consome.
        var consumidas = await db.ConfirmacoesAgente
            .IgnoreQueryFilters()
            .Where(c => c.Id == registro.Id && c.ConsumidaEmUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsumidaEmUtc, agora), cancellationToken);

        return consumidas == 1 ? SituacaoConfirmacao.Confirmada : SituacaoConfirmacao.JaUtilizada;
    }

    internal static string GerarCodigo() =>
        "cf-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();

    private static string Hash(string codigo) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(codigo))).ToLowerInvariant();
}

/// <summary>Textos comuns às respostas do protocolo de confirmação.</summary>
public static class MensagensConfirmacao
{
    public static string? Aviso(SituacaoConfirmacao? situacao) => situacao switch
    {
        SituacaoConfirmacao.NaoConfere =>
            "Os dados mudaram desde o último resumo (ou o código não confere): confirme este novo resumo com o usuário.",
        SituacaoConfirmacao.Expirada =>
            "O código anterior expirou: confirme este novo resumo com o usuário.",
        SituacaoConfirmacao.MesmoTurno =>
            "O código só vale depois que o usuário responder confirmando em uma nova mensagem. Mostre o resumo e aguarde o \"sim\".",
        _ => null
    };

    public static string JaExecutada(string ferramenta) => AgenteJson.Serializar(new
    {
        status = "ja_executado",
        operacao = ferramenta,
        sucesso = false,
        mensagem = "Esta confirmação já foi usada: a operação foi gravada antes e não será repetida.",
        proximoPasso = "Não chame de novo com o mesmo código. Se o usuário quiser outra operação igual, gere um novo resumo e peça uma nova confirmação."
    });
}
