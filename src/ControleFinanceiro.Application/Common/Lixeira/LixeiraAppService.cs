using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Lote;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using ControleFinanceiro.SharedKernel.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Common.Lixeira;

/// <summary>
/// Lixeira: lista o que foi excluído (por tipo, com os dias que faltam para o expurgo), restaura
/// (com os dependentes que saíram junto e os cadastros referenciados que também estejam na lixeira)
/// e expurga definitivamente o que passou de <see cref="TenantEntityExcluivel.DiasRetencao"/> dias.
/// </summary>
public sealed class LixeiraAppService(IAppDbContext db, IClock clock, ILogger<LixeiraAppService> logger)
{
    private sealed record Linha(string Tipo, Guid Id, string Descricao, decimal? Valor, DateTime ExcluidoEm, Guid? ExclusaoId, Guid? RegraId);

    public async Task<LixeiraListResponse> ListarAsync(string? tipo, int pagina, int tamanhoPagina, CancellationToken cancellationToken)
    {
        if (tipo is not null && !TiposLixeira.Todos.Contains(tipo))
            throw ValidationExceptionFactory.Create("tipo", $"Tipo inválido. Use: {string.Join(", ", TiposLixeira.Todos)}.");
        pagina = Math.Max(1, pagina);
        tamanhoPagina = Math.Clamp(tamanhoPagina, 1, 200);

        var linhas = new List<Linha>();
        bool Quer(params string[] tipos) => tipo is null || tipos.Contains(tipo);

        if (Quer(TiposLixeira.ContaPagar, TiposLixeira.ItemFatura))
        {
            var contas = await db.ContasPagar.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira).AsNoTracking()
                .Where(x => x.ExcluidoEmUtc != null)
                .Select(x => new { x.Id, x.Descricao, x.ValorLiquido, x.ExcluidoEmUtc, x.ExclusaoId, x.RegraRecorrenciaId, x.CartaoId })
                .ToListAsync(cancellationToken);
            linhas.AddRange(contas
                .Select(x => new Linha(x.CartaoId.HasValue ? TiposLixeira.ItemFatura : TiposLixeira.ContaPagar, x.Id, x.Descricao,
                    x.ValorLiquido, x.ExcluidoEmUtc!.Value, x.ExclusaoId, x.RegraRecorrenciaId))
                .Where(x => Quer(x.Tipo)));
        }

        if (Quer(TiposLixeira.ContaReceber))
        {
            linhas.AddRange((await db.ContasReceber.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira).AsNoTracking()
                    .Where(x => x.ExcluidoEmUtc != null)
                    .Select(x => new { x.Id, x.Descricao, x.ValorLiquido, x.ExcluidoEmUtc, x.ExclusaoId, x.RegraRecorrenciaId })
                    .ToListAsync(cancellationToken))
                .Select(x => new Linha(TiposLixeira.ContaReceber, x.Id, x.Descricao, x.ValorLiquido, x.ExcluidoEmUtc!.Value, x.ExclusaoId, x.RegraRecorrenciaId)));
        }

        if (Quer(TiposLixeira.Pessoa))
        {
            linhas.AddRange((await db.Pessoas.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira).AsNoTracking()
                    .Where(x => x.ExcluidoEmUtc != null)
                    .Select(x => new { x.Id, x.Nome, x.ExcluidoEmUtc, x.ExclusaoId })
                    .ToListAsync(cancellationToken))
                .Select(x => new Linha(TiposLixeira.Pessoa, x.Id, x.Nome, null, x.ExcluidoEmUtc!.Value, x.ExclusaoId, null)));
        }

        if (Quer(TiposLixeira.Categoria))
        {
            linhas.AddRange((await db.ContasGerenciais.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira).AsNoTracking()
                    .Where(x => x.ExcluidoEmUtc != null)
                    .Select(x => new { x.Id, x.Codigo, x.Descricao, x.ExcluidoEmUtc, x.ExclusaoId })
                    .ToListAsync(cancellationToken))
                .Select(x => new Linha(TiposLixeira.Categoria, x.Id,
                    string.IsNullOrWhiteSpace(x.Codigo) ? x.Descricao : $"{x.Codigo} - {x.Descricao}",
                    null, x.ExcluidoEmUtc!.Value, x.ExclusaoId, null)));
        }

        var regras = await db.RegrasRecorrencia.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira).AsNoTracking()
            .Where(x => x.ExcluidoEmUtc != null)
            .Select(x => new { x.Id, x.TemplateJson, x.ExcluidoEmUtc, x.ExclusaoId })
            .ToListAsync(cancellationToken);
        if (Quer(TiposLixeira.Recorrencia))
        {
            linhas.AddRange(regras.Select(x => new Linha(TiposLixeira.Recorrencia, x.Id, DescricaoTemplate(x.TemplateJson),
                null, x.ExcluidoEmUtc!.Value, x.ExclusaoId, null)));
        }

        // Ocorrências que saíram junto com a recorrência aparecem só como dependentes dela.
        var regrasPorExclusao = regras.Where(r => r.ExclusaoId.HasValue).ToDictionary(r => r.Id, r => r.ExclusaoId);
        bool Dependente(Linha l) => l.RegraId is { } regraId && regrasPorExclusao.TryGetValue(regraId, out var ex) && ex == l.ExclusaoId
            && l.Tipo != TiposLixeira.Recorrencia;
        var dependentes = await ContarOcorrenciasAsync(regrasPorExclusao.Keys.ToArray(), cancellationToken);

        var visiveis = linhas.Where(l => !Dependente(l)).OrderByDescending(l => l.ExcluidoEm).ToList();
        var agora = clock.UtcNow;
        var itens = visiveis
            .Skip((pagina - 1) * tamanhoPagina)
            .Take(tamanhoPagina)
            .Select(l =>
            {
                var expira = l.ExcluidoEm.AddDays(TenantEntityExcluivel.DiasRetencao);
                var dias = Math.Max(0, (int)Math.Ceiling((expira - agora).TotalDays));
                return new ItemLixeiraResponse(l.Tipo, l.Id, l.Descricao, l.Valor, l.ExcluidoEm, expira, dias,
                    l.Tipo == TiposLixeira.Recorrencia ? dependentes.GetValueOrDefault(l.Id) : 0);
            })
            .ToList();

        return new LixeiraListResponse(itens, visiveis.Count, pagina, tamanhoPagina);
    }

    private async Task<Dictionary<Guid, int>> ContarOcorrenciasAsync(Guid[] regraIds, CancellationToken cancellationToken)
    {
        if (regraIds.Length == 0)
            return [];
        var pagar = await db.ContasPagar.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .Where(x => x.ExcluidoEmUtc != null && x.RegraRecorrenciaId != null && regraIds.Contains(x.RegraRecorrenciaId.Value))
            .GroupBy(x => x.RegraRecorrenciaId!.Value).Select(g => new { g.Key, Total = g.Count() }).ToListAsync(cancellationToken);
        var receber = await db.ContasReceber.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .Where(x => x.ExcluidoEmUtc != null && x.RegraRecorrenciaId != null && regraIds.Contains(x.RegraRecorrenciaId.Value))
            .GroupBy(x => x.RegraRecorrenciaId!.Value).Select(g => new { g.Key, Total = g.Count() }).ToListAsync(cancellationToken);
        return pagar.Concat(receber).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.Total));
    }

    private static string DescricaoTemplate(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var campo in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(campo.Name, "Descricao", StringComparison.OrdinalIgnoreCase) && campo.Value.ValueKind == JsonValueKind.String)
                    return campo.Value.GetString() ?? "Recorrência";
            }
        }
        catch (JsonException)
        {
        }

        return "Recorrência";
    }

    /// <summary>Restaura um item (e o que saiu junto com ele). Devolve quantos registros voltaram.</summary>
    public async Task<int> RestaurarAsync(string tipo, Guid id, CancellationToken cancellationToken)
    {
        var restaurados = tipo switch
        {
            TiposLixeira.ContaPagar or TiposLixeira.ItemFatura => await RestaurarContaPagarAsync(id, cancellationToken),
            TiposLixeira.ContaReceber => await RestaurarContaReceberAsync(id, cancellationToken),
            TiposLixeira.Pessoa => await RestaurarPessoaAsync(id, cancellationToken),
            TiposLixeira.Categoria => await RestaurarCategoriaAsync(id, cancellationToken),
            TiposLixeira.Recorrencia => await RestaurarRecorrenciaAsync(id, cancellationToken),
            _ => throw ValidationExceptionFactory.Create("tipo", $"Tipo inválido. Use: {string.Join(", ", TiposLixeira.Todos)}.")
        };

        await db.SaveChangesAsync(cancellationToken);
        return restaurados;
    }

    private static T NaLixeira<T>(T? entidade) where T : TenantEntityExcluivel
    {
        if (entidade is null)
            throw new KeyNotFoundException("Item não encontrado na lixeira (pode já ter sido expurgado).");
        if (!entidade.NaLixeira)
            throw ValidationExceptionFactory.Create("id", "Este item não está na lixeira.");
        return entidade;
    }

    private async Task<int> RestaurarContaPagarAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = NaLixeira(await db.ContasPagar.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken));
        conta.RestaurarDaLixeira();
        var total = 1 + await RestaurarPessoasAsync([conta.RecebedorId, conta.PagadorId], cancellationToken);
        var categorias = await db.RateiosContaGerencial.Where(r => r.ContaPagarId == id).Select(r => (Guid?)r.ContaGerencialId).ToListAsync(cancellationToken);
        return total + await RestaurarCategoriasAsync(categorias, cancellationToken);
    }

    private async Task<int> RestaurarContaReceberAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = NaLixeira(await db.ContasReceber.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken));
        conta.RestaurarDaLixeira();
        var total = 1 + await RestaurarPessoasAsync([conta.RecebedorId, conta.PagadorId], cancellationToken);
        var categorias = await db.RateiosContaGerencial.Where(r => r.ContaReceberId == id).Select(r => (Guid?)r.ContaGerencialId).ToListAsync(cancellationToken);
        return total + await RestaurarCategoriasAsync(categorias, cancellationToken);
    }

    private async Task<int> RestaurarPessoaAsync(Guid id, CancellationToken cancellationToken)
    {
        var pessoa = NaLixeira(await db.Pessoas.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken));
        return await RestaurarPessoaAsync(pessoa, cancellationToken);
    }

    private async Task<int> RestaurarPessoaAsync(Pessoa pessoa, CancellationToken cancellationToken)
    {
        if (pessoa.CpfCnpj is not null && await db.Pessoas.AnyAsync(x => x.CpfCnpj == pessoa.CpfCnpj && x.Id != pessoa.Id, cancellationToken))
            throw ValidationExceptionFactory.Create("CpfCnpj",
                $"Já existe outra pessoa com o CPF/CNPJ de '{pessoa.Nome}'. Altere ou exclua a outra antes de restaurar.");

        var exclusaoId = pessoa.ExclusaoId;
        pessoa.RestaurarDaLixeira();
        var total = 1;

        // As memórias de estabelecimento que saíram junto voltam, salvo se a importação já aprendeu outra igual.
        var memorias = await db.MemoriasEstabelecimento.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .Where(x => x.ExclusaoId == exclusaoId && x.ExcluidoEmUtc != null)
            .ToListAsync(cancellationToken);
        foreach (var memoria in memorias)
        {
            if (await db.MemoriasEstabelecimento.AnyAsync(x => x.CartaoId == memoria.CartaoId && x.Chave == memoria.Chave, cancellationToken))
                continue;
            memoria.RestaurarDaLixeira();
            total++;
        }

        return total + await RestaurarCategoriasAsync([pessoa.ContaGerencialDespesaId, pessoa.ContaGerencialReceitaId], cancellationToken);
    }

    private async Task<int> RestaurarPessoasAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var lista = ids.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
        var naLixeira = await db.Pessoas.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .Where(x => lista.Contains(x.Id) && x.ExcluidoEmUtc != null)
            .ToListAsync(cancellationToken);
        var total = 0;
        foreach (var pessoa in naLixeira)
            total += await RestaurarPessoaAsync(pessoa, cancellationToken);
        return total;
    }

    private async Task<int> RestaurarCategoriaAsync(Guid id, CancellationToken cancellationToken)
    {
        var categoria = NaLixeira(await db.ContasGerenciais.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken));
        return await RestaurarCategoriaAsync(categoria, cancellationToken);
    }

    private async Task<int> RestaurarCategoriaAsync(ContaGerencial categoria, CancellationToken cancellationToken)
    {
        if (categoria.Codigo is not null && await db.ContasGerenciais.AnyAsync(x => x.Codigo == categoria.Codigo && x.Id != categoria.Id, cancellationToken))
            throw ValidationExceptionFactory.Create("Codigo",
                $"Já existe outra categoria com o código '{categoria.Codigo}'. Altere a outra antes de restaurar.");

        categoria.RestaurarDaLixeira();
        var total = 1 + await RestaurarCategoriasAsync([categoria.ContaPaiId], cancellationToken);
        return total + await RestaurarPessoasAsync([categoria.MembroPadraoId], cancellationToken);
    }

    private async Task<int> RestaurarCategoriasAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var lista = ids.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
        var naLixeira = await db.ContasGerenciais.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .Where(x => lista.Contains(x.Id) && x.ExcluidoEmUtc != null)
            .ToListAsync(cancellationToken);
        var total = 0;
        foreach (var categoria in naLixeira)
            total += await RestaurarCategoriaAsync(categoria, cancellationToken);
        return total;
    }

    private async Task<int> RestaurarRecorrenciaAsync(Guid id, CancellationToken cancellationToken)
    {
        var regra = NaLixeira(await db.RegrasRecorrencia.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken));
        var exclusaoId = regra.ExclusaoId;
        regra.RestaurarDaLixeira();

        var pagar = await db.ContasPagar.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .Where(x => x.RegraRecorrenciaId == id && x.ExclusaoId == exclusaoId && x.ExcluidoEmUtc != null)
            .ToListAsync(cancellationToken);
        var receber = await db.ContasReceber.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira)
            .Where(x => x.RegraRecorrenciaId == id && x.ExclusaoId == exclusaoId && x.ExcluidoEmUtc != null)
            .ToListAsync(cancellationToken);
        pagar.ForEach(x => x.RestaurarDaLixeira());
        receber.ForEach(x => x.RestaurarDaLixeira());
        return 1 + pagar.Count + receber.Count;
    }

    /// <summary>
    /// Expurgo definitivo (job diário, todas as famílias) do que está na lixeira há mais de
    /// <see cref="TenantEntityExcluivel.DiasRetencao"/> dias. Lançamentos primeiro (dependem dos
    /// cadastros); o que ainda for referenciado fica para a próxima rodada.
    /// </summary>
    public async Task<int> ExpurgarAsync(CancellationToken cancellationToken)
    {
        var limite = clock.UtcNow.AddDays(-TenantEntityExcluivel.DiasRetencao);
        var total = 0;
        total += await ExpurgarAsync(db.ContasPagar, limite, cancellationToken);
        total += await ExpurgarAsync(db.ContasReceber, limite, cancellationToken);
        total += await ExpurgarAsync(db.RegrasRecorrencia, limite, cancellationToken);
        total += await ExpurgarAsync(db.MemoriasEstabelecimento, limite, cancellationToken);
        total += await ExpurgarAsync(db.Pessoas, limite, cancellationToken);
        // Subcategorias antes das categorias-pai: repete enquanto avança.
        int rodada;
        do
        {
            rodada = await ExpurgarAsync(db.ContasGerenciais, limite, cancellationToken);
            total += rodada;
        }
        while (rodada > 0 && await db.ContasGerenciais.IgnoreQueryFilters().AnyAsync(x => x.ExcluidoEmUtc < limite, cancellationToken));

        return total;
    }

    private async Task<int> ExpurgarAsync<T>(DbSet<T> conjunto, DateTime limite, CancellationToken cancellationToken)
        where T : TenantEntityExcluivel
    {
        try
        {
            return await conjunto.IgnoreQueryFilters().Where(x => x.ExcluidoEmUtc < limite).ExecuteDeleteAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException || ex.GetType().Name.Contains("Postgres", StringComparison.Ordinal))
        {
            // Algum ainda referenciado: expurga um a um e deixa o restante para a próxima rodada.
            logger.LogInformation(ex, "Expurgo em bloco de {Tipo} falhou; seguindo item a item.", typeof(T).Name);
            var ids = await conjunto.IgnoreQueryFilters().Where(x => x.ExcluidoEmUtc < limite).Select(x => x.Id).ToListAsync(cancellationToken);
            var removidos = 0;
            foreach (var id in ids)
            {
                try
                {
                    removidos += await conjunto.IgnoreQueryFilters().Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken);
                }
                catch (Exception item) when (item is not OperationCanceledException)
                {
                    logger.LogInformation(item, "{Tipo} {Id} na lixeira ainda é referenciado; expurgo adiado.", typeof(T).Name, id);
                }
            }

            return removidos;
        }
    }
}
