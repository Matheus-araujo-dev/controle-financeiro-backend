using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

public sealed record SugestaoLancamento(
    Guid? ContaGerencialId,
    Guid? FormaPagamentoId,
    Guid? CartaoId,
    Guid? PagadorId,
    Guid? RecebedorId,
    Guid? ContaBancariaId,
    int Ocorrencias)
{
    public static readonly SugestaoLancamento Vazia = new(null, null, null, null, null, null, 0);
}

public interface ISugestaoLancamentoService
{
    /// <summary>Padrões dos lançamentos anteriores do mesmo fornecedor (ou da mesma descrição).</summary>
    Task<SugestaoLancamento> SugerirDespesaAsync(Guid? recebedorId, string? descricao, CancellationToken cancellationToken);

    /// <summary>Padrões dos recebimentos anteriores do mesmo pagador (ou da mesma descrição).</summary>
    Task<SugestaoLancamento> SugerirReceitaAsync(Guid? pagadorId, string? descricao, CancellationToken cancellationToken);

    /// <summary>Conta bancária com mais movimentações recentes.</summary>
    Task<Guid?> ContaBancariaMaisUsadaAsync(CancellationToken cancellationToken);
}

/// <summary>
/// "Memória" do agente: aprende com o que a família já lançou, para que a LLM
/// não precise perguntar categoria/forma de pagamento/cartão toda vez.
/// </summary>
public sealed class SugestaoLancamentoService(IAppDbContext db) : ISugestaoLancamentoService
{
    private const int JanelaHistorico = 40;

    public async Task<SugestaoLancamento> SugerirDespesaAsync(Guid? recebedorId, string? descricao, CancellationToken cancellationToken)
    {
        var consulta = db.ContasPagar.AsNoTracking().Where(c => c.StatusContaId != StatusConta.CanceladaId);

        List<LinhaHistorico> linhas;
        var porContraparte = recebedorId.HasValue;
        if (recebedorId.HasValue)
        {
            linhas = await consulta
                .Where(c => c.RecebedorId == recebedorId.Value)
                .OrderByDescending(c => c.DataEmissao)
                .Take(JanelaHistorico)
                .Select(c => new LinhaHistorico(c.Id, c.Descricao, c.FormaPagamentoId, c.CartaoId, c.PagadorId, c.RecebedorId, c.ContaBancariaId))
                .ToListAsync(cancellationToken);
        }
        else if (TermosBusca(descricao) is { Count: > 0 } termos)
        {
            foreach (var padrao in termos.Select(PadraoTolerante))
                consulta = consulta.Where(c => EF.Functions.Like(c.Descricao.ToLower(), padrao, PadraoLike.Escape));
            linhas = await PorDescricaoAsync(
                consulta
                    .OrderByDescending(c => c.DataEmissao)
                    .Take(CandidatosPorDescricao)
                    .Select(c => new LinhaHistorico(c.Id, c.Descricao, c.FormaPagamentoId, c.CartaoId, c.PagadorId, c.RecebedorId, c.ContaBancariaId)),
                termos, cancellationToken);
        }
        else
            return SugestaoLancamento.Vazia;

        if (linhas.Count == 0 && recebedorId.HasValue && TermosBusca(descricao).Count > 0)
            return await SugerirDespesaAsync(null, descricao, cancellationToken);

        var ids = linhas.Select(l => l.Id).ToList();
        var categorias = await db.RateiosContaGerencial.AsNoTracking()
            .Where(r => r.ContaPagarId.HasValue && ids.Contains(r.ContaPagarId.Value))
            .Select(r => new { Conta = r.ContaPagarId!.Value, r.ContaGerencialId, r.Valor })
            .ToListAsync(cancellationToken);

        // Pela descrição o vínculo é mais fraco: só sugere o que for maioria no histórico (PRD-03).
        return Consolidar(linhas, categorias
            .GroupBy(c => c.Conta)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Valor).First().ContaGerencialId),
            exigirMaioria: !porContraparte);
    }

    public async Task<SugestaoLancamento> SugerirReceitaAsync(Guid? pagadorId, string? descricao, CancellationToken cancellationToken)
    {
        var consulta = db.ContasReceber.AsNoTracking().Where(c => c.StatusContaId != StatusConta.CanceladaId);

        List<LinhaHistorico> linhas;
        var porContraparte = pagadorId.HasValue;
        if (pagadorId.HasValue)
        {
            linhas = await consulta
                .Where(c => c.PagadorId == pagadorId.Value)
                .OrderByDescending(c => c.DataEmissao)
                .Take(JanelaHistorico)
                .Select(c => new LinhaHistorico(c.Id, c.Descricao, c.FormaPagamentoId, c.CartaoId, c.PagadorId, c.RecebedorId, c.ContaBancariaId))
                .ToListAsync(cancellationToken);
        }
        else if (TermosBusca(descricao) is { Count: > 0 } termos)
        {
            foreach (var padrao in termos.Select(PadraoTolerante))
                consulta = consulta.Where(c => EF.Functions.Like(c.Descricao.ToLower(), padrao, PadraoLike.Escape));
            linhas = await PorDescricaoAsync(
                consulta
                    .OrderByDescending(c => c.DataEmissao)
                    .Take(CandidatosPorDescricao)
                    .Select(c => new LinhaHistorico(c.Id, c.Descricao, c.FormaPagamentoId, c.CartaoId, c.PagadorId, c.RecebedorId, c.ContaBancariaId)),
                termos, cancellationToken);
        }
        else
            return SugestaoLancamento.Vazia;

        if (linhas.Count == 0 && pagadorId.HasValue && TermosBusca(descricao).Count > 0)
            return await SugerirReceitaAsync(null, descricao, cancellationToken);

        var ids = linhas.Select(l => l.Id).ToList();
        var categorias = await db.RateiosContaGerencial.AsNoTracking()
            .Where(r => r.ContaReceberId.HasValue && ids.Contains(r.ContaReceberId.Value))
            .Select(r => new { Conta = r.ContaReceberId!.Value, r.ContaGerencialId, r.Valor })
            .ToListAsync(cancellationToken);

        // Pela descrição o vínculo é mais fraco: só sugere o que for maioria no histórico (PRD-03).
        return Consolidar(linhas, categorias
            .GroupBy(c => c.Conta)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Valor).First().ContaGerencialId),
            exigirMaioria: !porContraparte);
    }

    public async Task<Guid?> ContaBancariaMaisUsadaAsync(CancellationToken cancellationToken)
    {
        var mais = await db.MovimentacoesFinanceiras.AsNoTracking()
            .Where(m => m.ContaBancariaId.HasValue)
            .OrderByDescending(m => m.DataMovimentacao)
            .Take(200)
            .Select(m => m.ContaBancariaId!.Value)
            .ToListAsync(cancellationToken);

        return mais.Count == 0
            ? null
            : mais.GroupBy(id => id).OrderByDescending(g => g.Count()).First().Key;
    }

    /// <summary>Candidatos lidos do banco na busca por descrição, antes do filtro exato sem acento.</summary>
    private const int CandidatosPorDescricao = 200;

    /// <summary>
    /// Palavras que não identificam um lançamento ("conta de luz" × "conta de água"): fora da busca (PRD-03).
    /// </summary>
    private static readonly HashSet<string> PalavrasGenericas = new(StringComparer.Ordinal)
    {
        "conta", "contas", "pagamento", "pagto", "pgto", "compra", "compras", "despesa", "despesas", "receita",
        "receitas", "valor", "boleto", "fatura", "parcela", "parcelas", "referente", "ref", "mes", "mensal",
        "para", "pela", "pelo", "com", "sem", "das", "dos", "uma", "nos", "nas", "the"
    };

    /// <summary>
    /// Até duas palavras mais específicas (mais longas) da descrição, normalizadas sem acento, na ordem do texto.
    /// Ignora palavras genéricas, números e palavras com menos de 3 letras (PRD-03).
    /// </summary>
    public static IReadOnlyList<string> TermosBusca(string? descricao)
    {
        var tokens = CorrespondenciaTexto.Normalizar(descricao)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select((t, i) => (Token: t, Posicao: i))
            .Where(x => x.Token.Length >= 3 && !x.Token.All(char.IsDigit) && !PalavrasGenericas.Contains(x.Token))
            .GroupBy(x => x.Token)
            .Select(g => g.First())
            .ToList();

        return tokens
            .OrderByDescending(x => x.Token.Length)
            .ThenBy(x => x.Posicao)
            .Take(2)
            .OrderBy(x => x.Posicao)
            .Select(x => x.Token)
            .ToList();
    }

    /// <summary>
    /// Padrão do pré-filtro no banco que tolera acento: cada vogal e o "c" do termo viram o curinga de um
    /// caractere ("agua" → "%_g__%"), então "Água" passa; o filtro exato sem acento fica em
    /// <see cref="PorDescricaoAsync"/>.
    /// </summary>
    private static string PadraoTolerante(string termo) =>
        "%" + string.Concat(termo.Select(c => "aeiouc".Contains(c) ? "_" : PadraoLike.Escapar(c.ToString()))) + "%";

    /// <summary>Mantém só as linhas cuja descrição, sem acento, contém todos os termos; até a janela do histórico.</summary>
    private static async Task<List<LinhaHistorico>> PorDescricaoAsync(
        IQueryable<LinhaHistorico> candidatos, IReadOnlyList<string> termos, CancellationToken cancellationToken)
    {
        var lidos = await candidatos.ToListAsync(cancellationToken);
        return lidos
            .Where(l =>
            {
                var palavras = CorrespondenciaTexto.Normalizar(l.Descricao).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return termos.All(t => palavras.Any(p => p.StartsWith(t, StringComparison.Ordinal)));
            })
            .Take(JanelaHistorico)
            .ToList();
    }

    private static SugestaoLancamento Consolidar(
        IReadOnlyList<LinhaHistorico> linhas, IReadOnlyDictionary<Guid, Guid> categoriaPorConta, bool exigirMaioria)
    {
        if (linhas.Count == 0)
            return SugestaoLancamento.Vazia;

        return new SugestaoLancamento(
            Moda(linhas.Select(l => categoriaPorConta.TryGetValue(l.Id, out var c) ? c : (Guid?)null), exigirMaioria),
            Moda(linhas.Select(l => (Guid?)l.FormaPagamentoId), exigirMaioria),
            Moda(linhas.Select(l => l.CartaoId), exigirMaioria),
            Moda(linhas.Select(l => l.PagadorId), exigirMaioria),
            Moda(linhas.Select(l => l.RecebedorId), exigirMaioria),
            Moda(linhas.Select(l => l.ContaBancariaId), exigirMaioria),
            linhas.Count);
    }

    // Mais frequente; em empate vence o mais recente (as linhas vêm do mais recente para o mais antigo).
    // Com exigirMaioria, só vale se aparecer em mais da metade das linhas que têm o valor.
    private static Guid? Moda(IEnumerable<Guid?> valores, bool exigirMaioria)
    {
        var comValor = valores
            .Select((v, ordem) => (v, ordem))
            .Where(x => x.v.HasValue)
            .ToList();
        var vencedor = comValor
            .GroupBy(x => x.v!.Value)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Min(x => x.ordem))
            .FirstOrDefault();

        if (vencedor is null || (exigirMaioria && vencedor.Count() * 2 <= comValor.Count && comValor.Count > 1))
            return null;

        return vencedor.Key;
    }

    private sealed record LinhaHistorico(
        Guid Id,
        string Descricao,
        Guid FormaPagamentoId,
        Guid? CartaoId,
        Guid? PagadorId,
        Guid? RecebedorId,
        Guid? ContaBancariaId);
}
