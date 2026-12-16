using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Pagination;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Cadastros.Pessoas;

public sealed class PessoaAppService(IAppDbContext dbContext, ControleFinanceiro.SharedKernel.Abstractions.IClock? clock = null)
{
    /// <summary>O CPF/CNPJ é único dentro da família (a consulta já roda com o filtro do tenant).</summary>
    public const string MensagemCpfCnpjDuplicado = "Já existe uma pessoa com este CPF/CNPJ nesta família.";

    public async Task<PessoaListResponse> ListarAsync(PessoaListQueryRequest query, CancellationToken cancellationToken)
    {
        var consulta = dbContext.Pessoas.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var termo = PadraoLike.Contem(query.Search);
            consulta = consulta.Where(x =>
                EF.Functions.Like(x.Nome.ToLower(), termo, PadraoLike.Escape) ||
                (x.CpfCnpj != null && EF.Functions.Like(x.CpfCnpj.ToLower(), termo, PadraoLike.Escape)) ||
                (x.Email != null && EF.Functions.Like(x.Email.ToLower(), termo, PadraoLike.Escape)));
        }

        var tipos = MapearTiposFiltro(query);
        if (tipos.Count > 0)
        {
            consulta = consulta.Where(x => tipos.Contains(x.TipoPessoa));
        }

        if (query.Ativo.HasValue)
        {
            consulta = consulta.Where(x => x.Ativo == query.Ativo.Value);
        }

        var statusFiltro = (query.Status ?? []).Select(PessoaAvulsaAppService.MapearStatus).Distinct().ToArray();
        if (statusFiltro.Length > 0)
        {
            consulta = consulta.Where(x => statusFiltro.Contains(x.Status));
        }
        else if (query.IncluirAvulsas == false)
        {
            // Lista do cadastro: avulsas ficam fora (aparecem na busca dos combos e no filtro por situação).
            consulta = consulta.Where(x => x.Status != StatusPessoa.Avulsa);
        }

        if (query.EhPagador.HasValue)
        {
            consulta = consulta.Where(x => x.EhPagador == query.EhPagador.Value);
        }

        if (query.EhRecebedor.HasValue)
        {
            consulta = consulta.Where(x => x.EhRecebedor == query.EhRecebedor.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Documento))
        {
            var termoDoc = PadraoLike.Contem(query.Documento);
            consulta = consulta.Where(x => x.CpfCnpj != null && EF.Functions.Like(x.CpfCnpj.ToLower(), termoDoc, PadraoLike.Escape));
        }

        if (!string.IsNullOrWhiteSpace(query.Email))
        {
            var termoEmail = PadraoLike.Contem(query.Email);
            consulta = consulta.Where(x => x.Email != null && EF.Functions.Like(x.Email.ToLower(), termoEmail, PadraoLike.Escape));
        }

        if (!string.IsNullOrWhiteSpace(query.Telefone))
        {
            var termoTelefone = PadraoLike.Contem(query.Telefone);
            consulta = consulta.Where(x => x.Telefone != null && EF.Functions.Like(x.Telefone.ToLower(), termoTelefone, PadraoLike.Escape));
        }

        // Totalizadores sobre o conjunto FILTRADO (antes da paginação).
        var summaryRaw = await consulta
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Total = g.Count(),
                Ativos = g.Count(x => x.Ativo),
                Fisicas = g.Count(x => x.TipoPessoa == TipoPessoa.Fisica),
                Juridicas = g.Count(x => x.TipoPessoa == TipoPessoa.Juridica),
                Avulsas = g.Count(x => x.Status == StatusPessoa.Avulsa)
            })
            .SingleOrDefaultAsync(cancellationToken);

        var summary = new PessoaListSummaryResponse(
            summaryRaw?.Total ?? 0,
            summaryRaw?.Ativos ?? 0,
            (summaryRaw?.Total ?? 0) - (summaryRaw?.Ativos ?? 0),
            summaryRaw?.Fisicas ?? 0,
            summaryRaw?.Juridicas ?? 0,
            summaryRaw?.Avulsas ?? 0);

        var totalItems = summary.Total;

        consulta = (query.SortBy ?? string.Empty).ToLowerInvariant() switch
        {
            "tipopessoa" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.TipoPessoa).ThenByDescending(x => x.Nome)
                : consulta.OrderBy(x => x.TipoPessoa).ThenBy(x => x.Nome),
            "cpfcnpj" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.CpfCnpj).ThenByDescending(x => x.Nome)
                : consulta.OrderBy(x => x.CpfCnpj).ThenBy(x => x.Nome),
            "email" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Email).ThenByDescending(x => x.Nome)
                : consulta.OrderBy(x => x.Email).ThenBy(x => x.Nome),
            "telefone" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Telefone).ThenByDescending(x => x.Nome)
                : consulta.OrderBy(x => x.Telefone).ThenBy(x => x.Nome),
            "status" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Status).ThenByDescending(x => x.Nome)
                : consulta.OrderBy(x => x.Status).ThenBy(x => x.Nome),
            "ativo" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Ativo).ThenByDescending(x => x.Nome)
                : consulta.OrderBy(x => x.Ativo).ThenBy(x => x.Nome),
            _ => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Nome)
                : consulta.OrderBy(x => x.Nome)
        };

        var entidades = await consulta
            .ApplyPagination(query)
            .ToListAsync(cancellationToken);

        // Dados auxiliares da página em consultas em lote (sem N+1): chave Pix padrão e nomes das contas gerenciais.
        var pessoaIds = entidades.Select(x => x.Id).ToArray();
        var chavesPorPessoa = pessoaIds.Length == 0
            ? new Dictionary<Guid, PessoaChavePixResponse>()
            : (await dbContext.PessoasChavesPix.AsNoTracking()
                .Where(x => pessoaIds.Contains(x.PessoaId))
                .Select(x => new { x.PessoaId, x.Tipo, x.Chave, x.Padrao })
                .ToListAsync(cancellationToken))
                .GroupBy(x => x.PessoaId)
                .Select(g => new { g.Key, Chave = g.FirstOrDefault(x => x.Padrao) ?? (g.Count() == 1 ? g.First() : null) })
                .Where(x => x.Chave is not null)
                .ToDictionary(x => x.Key, x => new PessoaChavePixResponse(MapearTipoChavePix(x.Chave!.Tipo), x.Chave.Chave, x.Chave.Padrao));

        var contaIds = entidades
            .SelectMany(x => new[] { x.ContaGerencialDespesaId, x.ContaGerencialReceitaId })
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .Distinct()
            .ToArray();
        var nomesContas = contaIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await dbContext.ContasGerenciais.AsNoTracking()
                .Where(x => contaIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Descricao, cancellationToken);

        string? NomeConta(Guid? id) => id.HasValue && nomesContas.TryGetValue(id.Value, out var nome) ? nome : null;

        var items = entidades
            .Select(x => new PessoaResumoResponse(
                x.Id,
                x.Nome,
                MapearTipoPessoa(x.TipoPessoa),
                x.CpfCnpj,
                x.Email,
                x.Telefone,
                x.Ativo,
                x.EhPagador,
                x.EhRecebedor,
                x.ContaGerencialDespesaId,
                x.ContaGerencialReceitaId,
                PessoaAvulsaAppService.MapearStatus(x.Status),
                chavesPorPessoa.GetValueOrDefault(x.Id),
                NomeConta(x.ContaGerencialDespesaId),
                NomeConta(x.ContaGerencialReceitaId)))
            .ToArray();

        var paged = PagedResult<PessoaResumoResponse>.Create(items, query.Page, query.PageSize, totalItems);

        return new PessoaListResponse(
            paged.Items,
            paged.Page,
            paged.PageSize,
            paged.TotalItems,
            paged.TotalPages,
            summary);
    }

    private static IReadOnlyCollection<TipoPessoa> MapearTiposFiltro(PessoaListQueryRequest query)
    {
        var tipos = new List<TipoPessoa>();

        if (query.TiposPessoa is { Count: > 0 })
        {
            tipos.AddRange(query.TiposPessoa.Select(MapearTipoPessoa));
        }

        if (query.TipoPessoa.HasValue)
        {
            tipos.Add(MapearTipoPessoa(query.TipoPessoa.Value));
        }

        return tipos.Distinct().ToArray();
    }

    public async Task<PessoaDetalheResponse?> ObterPorIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var pessoa = await dbContext.Pessoas
            .AsNoTracking()
            .Include(x => x.ChavesPix)
            .Where(x => x.Id == id)
            .SingleOrDefaultAsync(cancellationToken);

        return pessoa is null ? null : MapearDetalhe(pessoa);
    }

    public async Task<PessoaDetalheResponse> CriarAsync(CriarPessoaRequest request, CancellationToken cancellationToken)
    {
        var documentoNormalizado = NormalizarDocumento(request.CpfCnpj);

        if (documentoNormalizado is not null &&
            await dbContext.Pessoas.AnyAsync(x => x.CpfCnpj == documentoNormalizado, cancellationToken))
        {
            throw ValidationExceptionFactory.Create("CpfCnpj", MensagemCpfCnpjDuplicado);
        }

        await ValidarContasGerenciaisPadraoAsync(request.ContaGerencialDespesaId, request.ContaGerencialReceitaId, cancellationToken);
        var pessoa = CriarPessoa(request);

        dbContext.Pessoas.Add(pessoa);
        await dbContext.SaveChangesAsync(cancellationToken);

        return MapearDetalhe(pessoa);
    }

    public async Task<PessoaDetalheResponse?> AtualizarAsync(
        Guid id,
        AtualizarPessoaRequest request,
        CancellationToken cancellationToken)
    {
        var pessoa = await dbContext.Pessoas
            .Include(x => x.ChavesPix)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (pessoa is null)
        {
            return null;
        }

        var documentoNormalizado = NormalizarDocumento(request.CpfCnpj);

        if (documentoNormalizado is not null &&
            await dbContext.Pessoas.AnyAsync(x => x.CpfCnpj == documentoNormalizado && x.Id != id, cancellationToken))
        {
            throw ValidationExceptionFactory.Create("CpfCnpj", MensagemCpfCnpjDuplicado);
        }

        await ValidarContasGerenciaisPadraoAsync(request.ContaGerencialDespesaId, request.ContaGerencialReceitaId, cancellationToken);

        try
        {
            var chavesPix = MapearChavesPix(request.ChavesPix);

            pessoa.AtualizarDadosBasicos(
                request.Nome,
                MapearTipoPessoa(request.TipoPessoa),
                request.CpfCnpj,
                request.Email,
                request.Telefone,
                request.Observacao,
                pessoa.Ativo,
                request.EhPagador,
                request.EhRecebedor,
                request.ContaGerencialDespesaId,
                request.ContaGerencialReceitaId);

            if (pessoa.ChavesPix.Count > 0)
            {
                dbContext.PessoasChavesPix.RemoveRange(pessoa.ChavesPix);
                pessoa.SubstituirChavesPix([]);
            }

            pessoa.SubstituirChavesPix(chavesPix);

            if (pessoa.ChavesPix.Count > 0)
            {
                dbContext.PessoasChavesPix.AddRange(pessoa.ChavesPix);
            }
        }
        catch (ArgumentException exception)
        {
            throw ConverterParaValidacao(exception);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return MapearDetalhe(pessoa);
    }

    public async Task<PessoaDetalheResponse?> DefinirAtivacaoAsync(Guid id, bool ativo, CancellationToken cancellationToken)
    {
        var pessoa = await dbContext.Pessoas.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (pessoa is null)
        {
            return null;
        }

        if (ativo)
        {
            pessoa.Ativar();
        }
        else
        {
            pessoa.Inativar();
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return MapearDetalhe(pessoa);
    }

    /// <summary>
    /// Exclui a pessoa (vai para a lixeira), mas só sem nenhum vínculo financeiro. Com qualquer
    /// vínculo — lançamento, reembolso (conta gerada), recorrência (ocorrência/template), plano,
    /// compra planejada, item de importação, padrão de cartão ou de categoria, ou rascunho de
    /// conciliação — recusa e orienta inativar. Memória de estabelecimento não bloqueia: sai junto.
    /// Retorna false quando a pessoa não existe no tenant.
    /// </summary>
    public async Task<bool> ExcluirAsync(Guid id, CancellationToken cancellationToken) =>
        (await ExcluirComDetalheAsync(id, cancellationToken)).Encontrada;

    /// <summary>
    /// Move a pessoa para a lixeira (restaurável por 30 dias). Memória de estabelecimento (aprendida
    /// na importação de fatura) não bloqueia: as memórias que apontam para a pessoa vão para a
    /// lixeira junto e voltam com ela na restauração.
    /// </summary>
    public async Task<ExclusaoPessoaResultado> ExcluirComDetalheAsync(Guid id, CancellationToken cancellationToken)
    {
        var pessoa = await dbContext.Pessoas
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (pessoa is null)
        {
            return new ExclusaoPessoaResultado(false, 0);
        }

        var vinculos = await ContarVinculosAsync(id, cancellationToken);
        if (vinculos.Count > 0)
        {
            throw ValidationExceptionFactory.Create("PessoaId",
                $"A pessoa '{pessoa.Nome}' não pode ser excluída porque tem vínculos: {string.Join(", ", vinculos)}. " +
                "Inative-a no cadastro para ela sair das opções sem apagar o histórico.");
        }

        var idTexto = id.ToString();
        var memorias = await dbContext.MemoriasEstabelecimento
            .Where(x => x.PreferenciasJson.Contains(idTexto))
            .ToListAsync(cancellationToken);

        var agora = clock?.UtcNow ?? DateTime.UtcNow;
        var exclusaoId = Guid.NewGuid();
        pessoa.MoverParaLixeira(agora, exclusaoId);
        foreach (var memoria in memorias)
        {
            memoria.MoverParaLixeira(agora, exclusaoId);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return new ExclusaoPessoaResultado(true, memorias.Count);
    }

    private async Task<List<string>> ContarVinculosAsync(Guid id, CancellationToken cancellationToken)
    {
        var vinculos = new List<string>();

        async Task AdicionarAsync(string rotulo, Task<int> contagem)
        {
            var total = await contagem;
            if (total > 0)
            {
                vinculos.Add($"{total} {rotulo}");
            }
        }

        await AdicionarAsync("conta(s) a pagar",
            dbContext.ContasPagar.CountAsync(x => x.RecebedorId == id || x.PagadorId == id, cancellationToken));
        await AdicionarAsync("conta(s) a receber (inclui reembolsos gerados)",
            dbContext.ContasReceber.CountAsync(x => x.PagadorId == id || x.RecebedorId == id, cancellationToken));
        await AdicionarAsync("plano(s)",
            dbContext.Planos.CountAsync(x => x.RecebedorId == id, cancellationToken));
        await AdicionarAsync("compra(s) planejada(s)",
            dbContext.ComprasPlanejadas.CountAsync(x => x.PagadorId == id, cancellationToken));
        await AdicionarAsync("item(ns) de importação do WhatsApp",
            dbContext.ItensImportadosWhatsapp.CountAsync(x => x.PagadorId == id, cancellationToken));
        await AdicionarAsync("categoria(s) com esta pessoa como membro padrão",
            dbContext.ContasGerenciais.CountAsync(x => x.MembroPadraoId == id, cancellationToken));
        await AdicionarAsync("cartão(ões) com esta pessoa como padrão",
            dbContext.Cartoes.CountAsync(
                x => x.RecebedorPadraoFaturaId == id || x.PagadorPadraoId == id, cancellationToken));

        // Vínculos guardados em JSON (sem FK): recorrência pelo template,
        // rascunho/sugestão de conciliação apontando para a pessoa.
        var idTexto = id.ToString();
        await AdicionarAsync("regra(s) de recorrência",
            dbContext.RegrasRecorrencia.CountAsync(x => x.TemplateJson.Contains(idTexto), cancellationToken));
        await AdicionarAsync("item(ns) de conciliação em revisão",
            dbContext.ItensConciliacao.CountAsync(
                x => (x.RascunhoJson != null && x.RascunhoJson.Contains(idTexto)) ||
                     (x.SugestaoJson != null && x.SugestaoJson.Contains(idTexto)),
                cancellationToken));

        return vinculos;
    }

    /// <summary>LOG-30: a conta padrão é sugerida depois como rateio; precisa existir no tenant, ser filha e do tipo certo.</summary>
    private async Task ValidarContasGerenciaisPadraoAsync(Guid? despesaId, Guid? receitaId, CancellationToken cancellationToken)
    {
        if (despesaId.HasValue)
            await ContaGerencialLancamentoValidator.ValidarContaLancavelPorTipoAsync(
                dbContext,
                despesaId.Value,
                TipoContaGerencial.Despesa,
                "ContaGerencialDespesaId",
                "Conta gerencial de despesa não encontrada.",
                "A conta gerencial de despesa padrão deve ser uma conta filha (lançável).",
                "A conta gerencial de despesa padrão deve ser do tipo despesa.",
                cancellationToken);

        if (receitaId.HasValue)
            await ContaGerencialLancamentoValidator.ValidarContaLancavelPorTipoAsync(
                dbContext,
                receitaId.Value,
                TipoContaGerencial.Receita,
                "ContaGerencialReceitaId",
                "Conta gerencial de receita não encontrada.",
                "A conta gerencial de receita padrão deve ser uma conta filha (lançável).",
                "A conta gerencial de receita padrão deve ser do tipo receita.",
                cancellationToken);
    }

    private static Pessoa CriarPessoa(CriarPessoaRequest request)
    {
        try
        {
            return Pessoa.Criar(
                request.Nome,
                MapearTipoPessoa(request.TipoPessoa),
                request.CpfCnpj,
                request.Email,
                request.Telefone,
                request.Observacao,
                MapearChavesPix(request.ChavesPix),
                true,
                request.EhPagador,
                request.EhRecebedor,
                request.ContaGerencialDespesaId,
                request.ContaGerencialReceitaId);
        }
        catch (ArgumentException exception)
        {
            throw ConverterParaValidacao(exception);
        }
    }

    private static ApplicationValidationException ConverterParaValidacao(ArgumentException exception)
    {
        var campo = exception.ParamName switch
        {
            "nome" => "Nome",
            "chavesPix" => "ChavesPix",
            "chave" => "ChavesPix",
            _ => "Request"
        };

        return ValidationExceptionFactory.Create(campo, exception.Message);
    }

    private static string? NormalizarDocumento(string? cpfCnpj)
    {
        if (string.IsNullOrWhiteSpace(cpfCnpj))
        {
            return null;
        }

        var digitos = new string(cpfCnpj.Where(char.IsDigit).ToArray());
        return string.IsNullOrWhiteSpace(digitos) ? null : digitos;
    }

    private static TipoPessoa MapearTipoPessoa(PessoaTipo tipoPessoa)
    {
        return tipoPessoa switch
        {
            PessoaTipo.Fisica => TipoPessoa.Fisica,
            PessoaTipo.Juridica => TipoPessoa.Juridica,
            // LOG-31: valor fora do enum vindo da query string/corpo é erro de validação (400), não 500.
            _ => throw ValidationExceptionFactory.Create("TipoPessoa", "Tipo de pessoa inválido.")
        };
    }

    private static PessoaTipo MapearTipoPessoa(TipoPessoa tipoPessoa)
    {
        return tipoPessoa switch
        {
            TipoPessoa.Fisica => PessoaTipo.Fisica,
            TipoPessoa.Juridica => PessoaTipo.Juridica,
            _ => throw new ArgumentOutOfRangeException(nameof(tipoPessoa))
        };
    }

    private static PessoaDetalheResponse MapearDetalhe(Pessoa pessoa)
    {
        return new PessoaDetalheResponse(
            pessoa.Id,
            pessoa.Nome,
            MapearTipoPessoa(pessoa.TipoPessoa),
            pessoa.CpfCnpj,
            pessoa.Email,
            pessoa.Telefone,
            pessoa.Observacao,
            pessoa.ChavesPix
                .OrderBy(x => x.Tipo)
                .ThenBy(x => x.Chave)
                .Select(x => new PessoaChavePixResponse(MapearTipoChavePix(x.Tipo), x.Chave, x.Padrao))
                .ToArray(),
            pessoa.Ativo,
            pessoa.CreatedAtUtc,
            pessoa.UpdatedAtUtc,
            pessoa.EhPagador,
            pessoa.EhRecebedor,
            pessoa.ContaGerencialDespesaId,
            pessoa.ContaGerencialReceitaId,
            PessoaAvulsaAppService.MapearStatus(pessoa.Status));
    }

    private static IReadOnlyCollection<ChavePixPlano> MapearChavesPix(IReadOnlyCollection<PessoaChavePixRequest>? chavesPix)
    {
        return (chavesPix ?? [])
            .Select(item => ChavePixPlano.Create(MapearTipoChavePix(item.Tipo), item.Chave, item.Padrao))
            .ToArray();
    }

    private static TipoChavePix MapearTipoChavePix(PessoaChavePixTipo tipo)
    {
        return tipo switch
        {
            PessoaChavePixTipo.CpfCnpj => TipoChavePix.CpfCnpj,
            PessoaChavePixTipo.Email => TipoChavePix.Email,
            PessoaChavePixTipo.Telefone => TipoChavePix.Telefone,
            PessoaChavePixTipo.Aleatoria => TipoChavePix.Aleatoria,
            _ => throw new ArgumentOutOfRangeException(nameof(tipo))
        };
    }

    private static PessoaChavePixTipo MapearTipoChavePix(TipoChavePix tipo)
    {
        return tipo switch
        {
            TipoChavePix.CpfCnpj => PessoaChavePixTipo.CpfCnpj,
            TipoChavePix.Email => PessoaChavePixTipo.Email,
            TipoChavePix.Telefone => PessoaChavePixTipo.Telefone,
            TipoChavePix.Aleatoria => PessoaChavePixTipo.Aleatoria,
            _ => throw new ArgumentOutOfRangeException(nameof(tipo))
        };
    }
}

/// <summary>Resultado da exclusão de pessoa: se existia e quantas memórias de estabelecimento saíram junto.</summary>
public sealed record ExclusaoPessoaResultado(bool Encontrada, int MemoriasRemovidas)
{
    public string? Detalhe => MemoriasRemovidas > 0 ? $"memória de estabelecimento removida ({MemoriasRemovidas})" : null;
}
