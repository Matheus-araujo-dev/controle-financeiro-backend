using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Referencias;

public enum TipoReferencia
{
    /// <summary>Qualquer conta gerencial (inclusive contas-pai).</summary>
    Categoria = 1,
    /// <summary>Conta gerencial de despesa que aceita lançamento (folha).</summary>
    CategoriaDespesa = 2,
    /// <summary>Conta gerencial de receita que aceita lançamento (folha).</summary>
    CategoriaReceita = 3,
    Pessoa = 4,
    ContaBancaria = 5,
    Cartao = 6,
    FormaPagamento = 7
}

public sealed record ItemReferencia(
    Guid Id,
    string Nome,
    string? Detalhe,
    bool Ativo,
    IReadOnlyList<string> Apelidos)
{
    public OpcaoSugerida ComoOpcao() => new(Id.ToString(), Nome, Detalhe);
}

public enum StatusResolucao
{
    Resolvida = 1,
    Ambigua = 2,
    NaoEncontrada = 3,

    /// <summary>O termo bate exatamente com um cadastro inativo (ou o ID é de um): não resolve para uso em lançamento.</summary>
    Inativa = 4
}

public sealed record ResolucaoReferencia(
    StatusResolucao Status,
    ItemReferencia? Item,
    IReadOnlyList<ItemReferencia> Candidatos);

public interface IReferenciaResolver
{
    /// <summary>Itens ativos do tipo, em ordem alfabética.</summary>
    Task<IReadOnlyList<ItemReferencia>> ListarAsync(TipoReferencia tipo, CancellationToken cancellationToken);

    /// <summary>
    /// Resolve um ID ou um nome (tolerante a acentos, caixa e erros de digitação).
    /// Cadastro inativo não resolve (StatusResolucao.Inativa), salvo quando
    /// <paramref name="permitirInativo"/> é true — campo identidade do próprio cadastro
    /// (ativar/excluir/atualizar) ou filtro de busca histórica.
    /// </summary>
    Task<ResolucaoReferencia> ResolverAsync(
        TipoReferencia tipo, string termo, CancellationToken cancellationToken, bool permitirInativo = false);

    /// <summary>Descarta o cache do tipo (ex.: após cadastrar uma pessoa nova).</summary>
    void Invalidar(TipoReferencia tipo);
}

/// <summary>
/// Resolve referências dentro do workspace corrente (os DbSets já aplicam o
/// filtro de tenant). O cache vale apenas para o escopo da requisição.
/// </summary>
public sealed class ReferenciaResolver(IAppDbContext db) : IReferenciaResolver
{
    private const double LimiarForte = 0.85;
    private const double LimiarSugestao = 0.45;
    private const double MargemEmpate = 0.05;
    private const int MaximoCandidatos = 8;

    private readonly Dictionary<TipoReferencia, IReadOnlyList<ItemReferencia>> _cache = [];

    public static string DescreverTipo(TipoReferencia tipo) => tipo switch
    {
        TipoReferencia.Categoria => "categoria (conta gerencial)",
        TipoReferencia.CategoriaDespesa => "categoria de despesa",
        TipoReferencia.CategoriaReceita => "categoria de receita",
        TipoReferencia.Pessoa => "pessoa",
        TipoReferencia.ContaBancaria => "conta bancária",
        TipoReferencia.Cartao => "cartão",
        TipoReferencia.FormaPagamento => "forma de pagamento",
        _ => tipo.ToString()
    };

    public async Task<IReadOnlyList<ItemReferencia>> ListarAsync(TipoReferencia tipo, CancellationToken cancellationToken) =>
        (await CarregarAsync(tipo, cancellationToken))
            .Where(i => i.Ativo)
            .OrderBy(i => i.Nome, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    public void Invalidar(TipoReferencia tipo)
    {
        _cache.Remove(tipo);
        if (tipo is TipoReferencia.Categoria or TipoReferencia.CategoriaDespesa or TipoReferencia.CategoriaReceita)
        {
            _cache.Remove(TipoReferencia.Categoria);
            _cache.Remove(TipoReferencia.CategoriaDespesa);
            _cache.Remove(TipoReferencia.CategoriaReceita);
        }
    }

    public async Task<ResolucaoReferencia> ResolverAsync(
        TipoReferencia tipo, string termo, CancellationToken cancellationToken, bool permitirInativo = false)
    {
        var itens = await CarregarAsync(tipo, cancellationToken);
        var ativos = itens.Where(i => i.Ativo).ToList();

        if (Guid.TryParse(termo, out var id))
        {
            var porId = itens.FirstOrDefault(i => i.Id == id);
            if (porId is null)
                return new ResolucaoReferencia(StatusResolucao.NaoEncontrada, null, ativos.Take(MaximoCandidatos).ToList());
            return porId.Ativo || permitirInativo
                ? new ResolucaoReferencia(StatusResolucao.Resolvida, porId, [])
                : new ResolucaoReferencia(StatusResolucao.Inativa, porId, ativos.Take(MaximoCandidatos).ToList());
        }

        if (!permitirInativo)
        {
            // Nome exato de um inativo (ex.: a duplicada "Pet love" inativada, com a "Petlove" ativa):
            // não resolve por semelhança para o ativo nem vira cadastro novo — avisa que está inativo.
            var inativoExato = itens
                .Where(i => !i.Ativo && Pontuar(termo, i) >= 0.999)
                .OrderBy(i => i.Nome, StringComparer.CurrentCultureIgnoreCase)
                .FirstOrDefault();
            if (inativoExato is not null)
            {
                var sugestoesAtivas = ativos
                    .Select(i => (Item: i, Nota: Pontuar(termo, i)))
                    .Where(x => x.Nota >= LimiarSugestao)
                    .OrderByDescending(x => x.Nota)
                    .Take(MaximoCandidatos)
                    .Select(x => x.Item)
                    .ToList();
                return new ResolucaoReferencia(StatusResolucao.Inativa, inativoExato, sugestoesAtivas);
            }
        }

        var pontuados = (permitirInativo ? itens : ativos)
            .Select(i => (Item: i, Nota: Pontuar(termo, i)))
            .Where(x => x.Nota > 0)
            .OrderByDescending(x => x.Nota)
            .ThenBy(x => x.Item.Nome, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var exatos = pontuados.Where(x => x.Nota >= 0.999).Select(x => x.Item).ToList();
        if (exatos.Count == 1)
            return new ResolucaoReferencia(StatusResolucao.Resolvida, exatos[0], []);
        if (exatos.Count > 1)
            return new ResolucaoReferencia(StatusResolucao.Ambigua, null, exatos.Take(MaximoCandidatos).ToList());

        if (pontuados.Count > 0 && pontuados[0].Nota >= LimiarForte)
        {
            var melhor = pontuados[0].Nota;
            var empatados = pontuados
                .Where(x => x.Nota >= LimiarForte && x.Nota >= melhor - MargemEmpate)
                .Select(x => x.Item)
                .ToList();

            return empatados.Count == 1
                ? new ResolucaoReferencia(StatusResolucao.Resolvida, empatados[0], [])
                : new ResolucaoReferencia(StatusResolucao.Ambigua, null, empatados.Take(MaximoCandidatos).ToList());
        }

        var sugestoes = pontuados
            .Where(x => x.Nota >= LimiarSugestao)
            .Select(x => x.Item)
            .Take(MaximoCandidatos)
            .ToList();

        return new ResolucaoReferencia(StatusResolucao.NaoEncontrada, null, sugestoes);
    }

    private static double Pontuar(string termo, ItemReferencia item)
    {
        var nota = CorrespondenciaTexto.Pontuar(termo, item.Nome);
        foreach (var apelido in item.Apelidos)
            nota = Math.Max(nota, CorrespondenciaTexto.Pontuar(termo, apelido) * 0.95);
        return nota;
    }

    private async Task<IReadOnlyList<ItemReferencia>> CarregarAsync(TipoReferencia tipo, CancellationToken ct)
    {
        if (_cache.TryGetValue(tipo, out var emCache))
            return emCache;

        var itens = tipo switch
        {
            TipoReferencia.Categoria => await CarregarCategoriasAsync(null, apenasLancaveis: false, ct),
            TipoReferencia.CategoriaDespesa => await CarregarCategoriasAsync(TipoContaGerencial.Despesa, apenasLancaveis: true, ct),
            TipoReferencia.CategoriaReceita => await CarregarCategoriasAsync(TipoContaGerencial.Receita, apenasLancaveis: true, ct),
            TipoReferencia.Pessoa => await CarregarPessoasAsync(ct),
            TipoReferencia.ContaBancaria => await CarregarContasBancariasAsync(ct),
            TipoReferencia.Cartao => await CarregarCartoesAsync(ct),
            TipoReferencia.FormaPagamento => await CarregarFormasPagamentoAsync(ct),
            _ => throw new ArgumentOutOfRangeException(nameof(tipo), tipo, null)
        };

        _cache[tipo] = itens;
        return itens;
    }

    private async Task<IReadOnlyList<ItemReferencia>> CarregarCategoriasAsync(
        TipoContaGerencial? tipoConta, bool apenasLancaveis, CancellationToken ct)
    {
        var contas = await db.ContasGerenciais.AsNoTracking()
            .Select(x => new { x.Id, x.Descricao, x.Codigo, x.Tipo, x.ContaPaiId, x.Ativo })
            .ToListAsync(ct);

        var porId = contas.ToDictionary(x => x.Id);
        var pais = contas.Where(x => x.ContaPaiId.HasValue).Select(x => x.ContaPaiId!.Value).ToHashSet();

        return contas
            .Where(x => tipoConta is null || x.Tipo == tipoConta)
            .Where(x => !apenasLancaveis || !pais.Contains(x.Id))
            .Select(x =>
            {
                var pai = x.ContaPaiId.HasValue && porId.TryGetValue(x.ContaPaiId.Value, out var p) ? p.Descricao : null;
                var detalhe = string.Join(" · ", new[]
                {
                    pai is null ? null : $"{pai} › {x.Descricao}",
                    x.Tipo == TipoContaGerencial.Despesa ? "despesa" : "receita",
                    x.Codigo
                }.Where(s => !string.IsNullOrWhiteSpace(s)));

                var apelidos = new List<string>();
                if (!string.IsNullOrWhiteSpace(x.Codigo)) apelidos.Add(x.Codigo);
                if (pai is not null) apelidos.Add($"{pai} {x.Descricao}");

                return new ItemReferencia(x.Id, x.Descricao, detalhe, x.Ativo, apelidos);
            })
            .ToList();
    }

    private async Task<IReadOnlyList<ItemReferencia>> CarregarPessoasAsync(CancellationToken ct) =>
        (await db.Pessoas.AsNoTracking()
            .Select(x => new { x.Id, x.Nome, x.Ativo, x.EhPagador, x.EhRecebedor, x.CpfCnpj })
            .ToListAsync(ct))
        .Select(x => new ItemReferencia(
            x.Id,
            x.Nome,
            x is { EhPagador: true, EhRecebedor: true } ? "membro/pessoa" : x.EhRecebedor ? "recebedor" : "pagador",
            x.Ativo,
            string.IsNullOrWhiteSpace(x.CpfCnpj) ? [] : [x.CpfCnpj]))
        .ToList();

    private async Task<IReadOnlyList<ItemReferencia>> CarregarContasBancariasAsync(CancellationToken ct) =>
        (await db.ContasBancarias.AsNoTracking()
            .Select(x => new { x.Id, x.Nome, x.Banco, x.Agencia, x.NumeroConta, x.Ativo })
            .ToListAsync(ct))
        .Select(x => new ItemReferencia(
            x.Id,
            x.Nome,
            string.Join(" · ", new[] { x.Banco, x.NumeroConta }.Where(s => !string.IsNullOrWhiteSpace(s))),
            x.Ativo,
            string.IsNullOrWhiteSpace(x.Banco) ? [] : [x.Banco, $"{x.Banco} {x.Nome}"]))
        .ToList();

    private async Task<IReadOnlyList<ItemReferencia>> CarregarCartoesAsync(CancellationToken ct) =>
        (await db.Cartoes.AsNoTracking()
            .Select(x => new { x.Id, x.Nome, x.Bandeira, x.NumeroFinal, x.DiaFechamentoFatura, x.DiaVencimentoFatura, x.Ativo })
            .ToListAsync(ct))
        .Select(x => new ItemReferencia(
            x.Id,
            x.Nome,
            $"{x.Bandeira} final {x.NumeroFinal} · fecha dia {x.DiaFechamentoFatura}, vence dia {x.DiaVencimentoFatura}",
            x.Ativo,
            [x.NumeroFinal, $"{x.Bandeira} {x.NumeroFinal}", $"final {x.NumeroFinal}"]))
        .ToList();

    private async Task<IReadOnlyList<ItemReferencia>> CarregarFormasPagamentoAsync(CancellationToken ct) =>
        (await db.FormasPagamento.AsNoTracking()
            .Select(x => new { x.Id, x.Nome, x.Tipo, x.EhCartao, x.BaixarAutomaticamente, x.Ativo })
            .ToListAsync(ct))
        .Select(x => new ItemReferencia(
            x.Id,
            x.Nome,
            x.EhCartao ? "cartão de crédito (vai para a fatura)"
                : x.BaixarAutomaticamente ? $"{x.Tipo} · baixa automática (exige conta bancária)"
                : x.Tipo.ToString(),
            x.Ativo,
            [x.Tipo.ToString()]))
        .ToList();
}
