using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Pagination;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Cadastros.ContasGerenciais;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Cadastros.ContasGerenciais;

public sealed class ContaGerencialAppService(
    IAppDbContext dbContext,
    ContasGerenciaisPadraoSeedService padraoSeedService)
{
    public async Task<PagedResult<ContaGerencialResumoResponse>> ListarAsync(
        ContaGerencialListQueryRequest query,
        CancellationToken cancellationToken)
    {
        var consulta = dbContext.ContasGerenciais.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var termo = PadraoLike.Contem(query.Search);
            consulta = consulta.Where(x =>
                EF.Functions.Like(x.Descricao.ToLower(), termo, PadraoLike.Escape) ||
                (x.Codigo != null && EF.Functions.Like(x.Codigo.ToLower(), termo, PadraoLike.Escape)));
        }

        if (query.Tipo.HasValue)
        {
            consulta = consulta.Where(x => x.Tipo == MapearTipo(query.Tipo.Value));
        }

        if (query.Tipos is { Count: > 0 })
        {
            var tipos = query.Tipos.Select(MapearTipo).ToArray();
            consulta = consulta.Where(x => tipos.Contains(x.Tipo));
        }

        if (query.ContaPaiId.HasValue)
        {
            consulta = consulta.Where(x => x.ContaPaiId == query.ContaPaiId.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.ContaPai))
        {
            var contaPai = PadraoLike.Contem(query.ContaPai);
            consulta = consulta.Where(x =>
                x.ContaPaiId.HasValue &&
                dbContext.ContasGerenciais.Any(parent =>
                    parent.Id == x.ContaPaiId.Value &&
                    EF.Functions.Like(parent.Descricao.ToLower(), contaPai, PadraoLike.Escape)));
        }

        if (query.MembroPadraoId.HasValue)
        {
            consulta = consulta.Where(x => x.MembroPadraoId == query.MembroPadraoId.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.MembroPadrao))
        {
            var membroPadrao = PadraoLike.Contem(query.MembroPadrao);
            consulta = consulta.Where(x =>
                x.MembroPadraoId.HasValue &&
                dbContext.Pessoas.Any(pessoa =>
                    pessoa.Id == x.MembroPadraoId.Value &&
                    EF.Functions.Like(pessoa.Nome.ToLower(), membroPadrao, PadraoLike.Escape)));
        }

        if (query.Ativo.HasValue)
        {
            consulta = consulta.Where(x => x.Ativo == query.Ativo.Value);
        }

        if (query.AceitaLancamentos.HasValue)
        {
            consulta = query.AceitaLancamentos.Value
                ? consulta.Where(x => !dbContext.ContasGerenciais.Any(child => child.ContaPaiId == x.Id))
                : consulta.Where(x => dbContext.ContasGerenciais.Any(child => child.ContaPaiId == x.Id));
        }

        if (query.EhPadraoRecebimentoFaturaCartao.HasValue)
        {
            consulta = consulta.Where(x => x.EhPadraoRecebimentoFaturaCartao == query.EhPadraoRecebimentoFaturaCartao.Value);
        }

        consulta = (query.SortBy ?? string.Empty).ToLowerInvariant() switch
        {
            "codigo" => query.SortDirection == SortDirection.Desc
                ? consulta
                    .OrderByDescending(x => x.Codigo == null)
                    .ThenByDescending(x => x.Codigo)
                    .ThenByDescending(x => x.Descricao)
                : consulta
                    .OrderBy(x => x.Codigo == null)
                    .ThenBy(x => x.Codigo)
                    .ThenBy(x => x.Descricao),
            "tipo" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Tipo).ThenByDescending(x => x.Descricao)
                : consulta.OrderBy(x => x.Tipo).ThenBy(x => x.Descricao),
            "contapaidescricao" => query.SortDirection == SortDirection.Desc
                ? consulta
                    .OrderByDescending(x => dbContext.ContasGerenciais
                        .Where(parent => parent.Id == x.ContaPaiId)
                        .Select(parent => parent.Descricao)
                        .FirstOrDefault())
                    .ThenByDescending(x => x.Descricao)
                : consulta
                    .OrderBy(x => dbContext.ContasGerenciais
                        .Where(parent => parent.Id == x.ContaPaiId)
                        .Select(parent => parent.Descricao)
                        .FirstOrDefault())
                    .ThenBy(x => x.Descricao),
            "membropadraonome" => query.SortDirection == SortDirection.Desc
                ? consulta
                    .OrderByDescending(x => dbContext.Pessoas
                        .Where(pessoa => pessoa.Id == x.MembroPadraoId)
                        .Select(pessoa => pessoa.Nome)
                        .FirstOrDefault())
                    .ThenByDescending(x => x.Descricao)
                : consulta
                    .OrderBy(x => dbContext.Pessoas
                        .Where(pessoa => pessoa.Id == x.MembroPadraoId)
                        .Select(pessoa => pessoa.Nome)
                        .FirstOrDefault())
                    .ThenBy(x => x.Descricao),
            "aceitalancamentos" => query.SortDirection == SortDirection.Desc
                ? consulta
                    .OrderByDescending(x => !dbContext.ContasGerenciais.Any(child => child.ContaPaiId == x.Id))
                    .ThenByDescending(x => x.Descricao)
                : consulta
                    .OrderBy(x => !dbContext.ContasGerenciais.Any(child => child.ContaPaiId == x.Id))
                    .ThenBy(x => x.Descricao),
            "ehpadraorecebimentofaturacartao" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.EhPadraoRecebimentoFaturaCartao).ThenByDescending(x => x.Descricao)
                : consulta.OrderBy(x => x.EhPadraoRecebimentoFaturaCartao).ThenBy(x => x.Descricao),
            "ativo" => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Ativo).ThenByDescending(x => x.Descricao)
                : consulta.OrderBy(x => x.Ativo).ThenBy(x => x.Descricao),
            _ => query.SortDirection == SortDirection.Desc
                ? consulta.OrderByDescending(x => x.Descricao)
                : consulta.OrderBy(x => x.Descricao)
        };

        var totalItems = await consulta.CountAsync(cancellationToken);
        var entidades = await consulta.ApplyPagination(query).ToListAsync(cancellationToken);
        var entidadesIds = entidades.Select(x => x.Id).ToArray();
        var contasPai = entidades
            .Where(x => x.ContaPaiId.HasValue)
            .Select(x => x.ContaPaiId!.Value)
            .Distinct()
            .ToArray();
        var contasComFilhos = await dbContext.ContasGerenciais.AsNoTracking()
            .Where(x => x.ContaPaiId.HasValue && entidadesIds.Contains(x.ContaPaiId.Value))
            .Select(x => x.ContaPaiId!.Value)
            .Distinct()
            .ToArrayAsync(cancellationToken);
        var descricoesPai = await dbContext.ContasGerenciais.AsNoTracking()
            .Where(x => contasPai.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Descricao, cancellationToken);
        var responsaveisPadraoIds = entidades
            .Where(x => x.MembroPadraoId.HasValue)
            .Select(x => x.MembroPadraoId!.Value)
            .Distinct()
            .ToArray();
        var responsaveisPadrao = await dbContext.Pessoas.AsNoTracking()
            .Where(x => responsaveisPadraoIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Nome, cancellationToken);
        var contasContrariaIds = entidades
            .Where(x => x.ContaGerencialContrariaId.HasValue)
            .Select(x => x.ContaGerencialContrariaId!.Value)
            .Distinct()
            .ToArray();
        var contasContrarias = await dbContext.ContasGerenciais.AsNoTracking()
            .Where(x => contasContrariaIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Descricao, cancellationToken);
        var contasComFilhosSet = contasComFilhos.ToHashSet();
        var items = entidades
            .Select(x => new ContaGerencialResumoResponse(
                x.Id,
                x.Codigo,
                x.Descricao,
                MapearTipo(x.Tipo),
                x.ContaPaiId,
                x.ContaPaiId.HasValue && descricoesPai.TryGetValue(x.ContaPaiId.Value, out var descricaoPai)
                    ? descricaoPai
                    : null,
                x.MembroPadraoId,
                x.MembroPadraoId.HasValue && responsaveisPadrao.TryGetValue(x.MembroPadraoId.Value, out var membroPadraoNome)
                    ? membroPadraoNome
                    : null,
                x.Ativo,
                !contasComFilhosSet.Contains(x.Id),
                x.EhPadraoRecebimentoFaturaCartao,
                x.ContaGerencialContrariaId,
                x.ContaGerencialContrariaId.HasValue && contasContrarias.TryGetValue(x.ContaGerencialContrariaId.Value, out var contaContrariaNome)
                    ? contaContrariaNome
                    : null))
            .ToArray();

        return PagedResult<ContaGerencialResumoResponse>.Create(items, query.Page, query.PageSize, totalItems);
    }

    /// <summary>Ativa ou inativa (tela PATCH .../ativar|inativar e MCP gerenciar_categoria com ativo).</summary>
    public async Task<ContaGerencialDetalheResponse?> DefinirAtivacaoAsync(Guid id, bool ativo, CancellationToken cancellationToken)
    {
        var atual = await ObterPorIdAsync(id, cancellationToken);
        if (atual is null) return null;
        return await AtualizarAsync(id, new AtualizarContaGerencialRequest(atual.Codigo, atual.Descricao, atual.Tipo, atual.ContaPaiId,
            atual.MembroPadraoId, ativo, atual.EhPadraoRecebimentoFaturaCartao, atual.ContaGerencialContrariaId), cancellationToken);
    }

    public async Task<ContaGerencialDetalheResponse?> ObterPorIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasGerenciais.AsNoTracking()
            .Where(x => x.Id == id)
            .SingleOrDefaultAsync(cancellationToken);

        if (conta is null)
        {
            return null;
        }

        var contaPaiDescricao = conta.ContaPaiId.HasValue
            ? await dbContext.ContasGerenciais.AsNoTracking()
                .Where(parent => parent.Id == conta.ContaPaiId.Value)
                .Select(parent => parent.Descricao)
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        var membroPadraoNome = conta.MembroPadraoId.HasValue
            ? await dbContext.Pessoas.AsNoTracking()
                .Where(pessoa => pessoa.Id == conta.MembroPadraoId.Value)
                .Select(pessoa => pessoa.Nome)
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        var aceitaLancamentos = !await dbContext.ContasGerenciais.AsNoTracking()
            .AnyAsync(x => x.ContaPaiId == conta.Id, cancellationToken);
        var contaContrariaNome = conta.ContaGerencialContrariaId.HasValue
            ? await dbContext.ContasGerenciais.AsNoTracking()
                .Where(x => x.Id == conta.ContaGerencialContrariaId.Value)
                .Select(x => x.Descricao)
                .SingleOrDefaultAsync(cancellationToken)
            : null;

        return new ContaGerencialDetalheResponse(
            conta.Id,
            conta.Codigo,
            conta.Descricao,
            MapearTipo(conta.Tipo),
            conta.ContaPaiId,
            contaPaiDescricao,
            conta.MembroPadraoId,
            membroPadraoNome,
            conta.Ativo,
            aceitaLancamentos,
            conta.EhPadraoRecebimentoFaturaCartao,
            conta.CreatedAtUtc,
            conta.UpdatedAtUtc,
            conta.ContaGerencialContrariaId,
            contaContrariaNome);
    }

    public async Task<ContaGerencialDetalheResponse> CriarAsync(
        CriarContaGerencialRequest request,
        CancellationToken cancellationToken)
    {
        await ValidarHierarquiaAsync(null, request.ContaPaiId, cancellationToken);
        await ValidarNovoPaiSemLancamentosAsync(request.ContaPaiId, cancellationToken);
        var tipoEfetivo = await ResolverTipoEfetivoAsync(request.Tipo, request.ContaPaiId, cancellationToken);
        await ValidarPadraoRecebimentoFaturaAsync(null, tipoEfetivo, request.EhPadraoRecebimentoFaturaCartao, cancellationToken);
        await ValidarMembroPadraoAsync(request.MembroPadraoId, cancellationToken);
        await ValidarContaContrariaAsync(null, request.ContaGerencialContrariaId, MapearTipo(tipoEfetivo), cancellationToken);
        var codigo = await ResolverCodigoAsync(request.Codigo, request.ContaPaiId, cancellationToken);
        await ValidarCodigoUnicoAsync(codigo, null, cancellationToken);

        ContaGerencial conta;

        try
        {
            conta = ContaGerencial.Criar(
                codigo,
                request.Descricao,
                MapearTipo(tipoEfetivo),
                request.ContaPaiId,
                request.MembroPadraoId,
                request.Ativo,
                request.EhPadraoRecebimentoFaturaCartao,
                request.ContaGerencialContrariaId);
        }
        catch (ArgumentException exception)
        {
            throw ConverterParaValidacao(exception);
        }

        dbContext.ContasGerenciais.Add(conta);
        await dbContext.SaveChangesAsync(cancellationToken);

        return await ObterPorIdAsync(conta.Id, cancellationToken)
            ?? throw new InvalidOperationException("Conta gerencial criada não foi encontrada.");
    }

    public async Task<ContaGerencialDetalheResponse?> AtualizarAsync(
        Guid id,
        AtualizarContaGerencialRequest request,
        CancellationToken cancellationToken)
    {
        var conta = await dbContext.ContasGerenciais.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (conta is null)
        {
            return null;
        }

        await ValidarHierarquiaAsync(id, request.ContaPaiId, cancellationToken);
        if (request.ContaPaiId != conta.ContaPaiId)
            await ValidarNovoPaiSemLancamentosAsync(request.ContaPaiId, cancellationToken);
        var tipoEfetivo = await ResolverTipoEfetivoAsync(request.Tipo, request.ContaPaiId, cancellationToken);
        // INT-43: o tipo das subcontas é herdado; mudar o tipo de uma conta-pai deixaria filhos com
        // o tipo antigo (DRE e orçamento distorcidos).
        if (MapearTipo(tipoEfetivo) != conta.Tipo &&
            await dbContext.ContasGerenciais.AnyAsync(x => x.ContaPaiId == id, cancellationToken))
            throw ValidationExceptionFactory.Create("Tipo",
                "Esta conta tem subcontas: não é possível mudar o tipo dela. Mova ou altere as subcontas antes.");
        await ValidarPadraoRecebimentoFaturaAsync(id, tipoEfetivo, request.EhPadraoRecebimentoFaturaCartao, cancellationToken);
        await ValidarMembroPadraoAsync(request.MembroPadraoId, cancellationToken);
        await ValidarContaContrariaAsync(id, request.ContaGerencialContrariaId, MapearTipo(tipoEfetivo), cancellationToken);
        // INT-44: sem código informado, mantém o atual (só gera se a conta ainda não tem).
        var codigo = string.IsNullOrWhiteSpace(request.Codigo) && !string.IsNullOrWhiteSpace(conta.Codigo)
            ? conta.Codigo
            : await ResolverCodigoAsync(request.Codigo, request.ContaPaiId, cancellationToken, id);
        await ValidarCodigoUnicoAsync(codigo, id, cancellationToken);

        try
        {
            conta.Atualizar(
                codigo,
                request.Descricao,
                MapearTipo(tipoEfetivo),
                request.ContaPaiId,
                request.MembroPadraoId,
                request.Ativo,
                request.EhPadraoRecebimentoFaturaCartao,
                request.ContaGerencialContrariaId);
        }
        catch (ArgumentException exception)
        {
            throw ConverterParaValidacao(exception);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return await ObterPorIdAsync(id, cancellationToken);
    }

    public async Task<SeedPlanoInicialResponse> SeedPlanoInicialAsync(CancellationToken cancellationToken)
    {
        var familiaId = dbContext.WorkspaceCorrente
            ?? throw new InvalidOperationException("Workspace nao definido.");
        var criadas = await padraoSeedService.SeedAsync(familiaId, cancellationToken);
        return new SeedPlanoInicialResponse(criadas);
    }

    private async Task<string?> ResolverCodigoAsync(
        string? codigoInformado,
        Guid? contaPaiId,
        CancellationToken cancellationToken,
        Guid? contaIdAtual = null)
    {
        if (!string.IsNullOrWhiteSpace(codigoInformado))
        {
            return codigoInformado.Trim();
        }

        if (!contaPaiId.HasValue)
        {
            var codigosRaiz = await dbContext.ContasGerenciais.AsNoTracking()
                .Where(x => x.ContaPaiId == null && x.Codigo != null)
                .Where(x => !contaIdAtual.HasValue || x.Id != contaIdAtual.Value)
                .Select(x => x.Codigo!)
                .ToListAsync(cancellationToken);

            var maiorCodigoRaiz = codigosRaiz
                .Where(x => !x.Contains('.'))
                .Select(x => int.TryParse(x, out var numero) ? numero : (int?)null)
                .Max();

            // INT-44: mesmo formato do plano padrão (1, 2, 2.10), sem zero à esquerda.
            return ((maiorCodigoRaiz ?? 0) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var codigoPai = await dbContext.ContasGerenciais.AsNoTracking()
            .Where(x => x.Id == contaPaiId.Value)
            .Select(x => x.Codigo)
            .SingleOrDefaultAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(codigoPai))
        {
            return null;
        }

        var codigosFilhos = await dbContext.ContasGerenciais.AsNoTracking()
            .Where(x => x.ContaPaiId == contaPaiId.Value && x.Codigo != null)
            .Where(x => !contaIdAtual.HasValue || x.Id != contaIdAtual.Value)
            .Select(x => x.Codigo!)
            .ToListAsync(cancellationToken);

        var prefixo = $"{codigoPai}.";
        var maiorSufixo = codigosFilhos
            .Where(x => x.StartsWith(prefixo, StringComparison.OrdinalIgnoreCase))
            .Select(x => x[prefixo.Length..])
            .Where(x => !x.Contains('.'))
            .Select(x => int.TryParse(x, out var numero) ? numero : (int?)null)
            .Max();

        return $"{codigoPai}.{((maiorSufixo ?? 0) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    /// <summary>INT-44: código repetido vira erro de validação (400), não violação do índice único (500).</summary>
    private async Task ValidarCodigoUnicoAsync(string? codigo, Guid? contaIdAtual, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(codigo))
        {
            return;
        }

        var normalizado = codigo.Trim();
        if (await dbContext.ContasGerenciais.AnyAsync(
                x => x.Codigo == normalizado && (!contaIdAtual.HasValue || x.Id != contaIdAtual.Value), cancellationToken))
        {
            throw ValidationExceptionFactory.Create("Codigo", $"Já existe uma conta gerencial com o código '{normalizado}'.");
        }
    }

    /// <summary>
    /// INT-43: conta-pai não aceita lançamento. Uma conta que já tem rateios não pode virar pai:
    /// os lançamentos ficariam numa conta não lançável e não poderiam mais ser editados.
    /// </summary>
    private async Task ValidarNovoPaiSemLancamentosAsync(Guid? contaPaiId, CancellationToken cancellationToken)
    {
        if (!contaPaiId.HasValue)
        {
            return;
        }

        if (await dbContext.RateiosContaGerencial.AnyAsync(x => x.ContaGerencialId == contaPaiId.Value, cancellationToken))
        {
            throw ValidationExceptionFactory.Create("ContaPaiId",
                "A conta escolhida como pai já tem lançamentos. Escolha outra conta ou mova os lançamentos antes.");
        }
    }

    private async Task ValidarHierarquiaAsync(Guid? contaId, Guid? contaPaiId, CancellationToken cancellationToken)
    {
        if (!contaPaiId.HasValue)
        {
            return;
        }

        if (contaId.HasValue && contaId.Value == contaPaiId.Value)
        {
            throw ValidationExceptionFactory.Create("ContaPaiId", "Conta pai não pode ser a própria conta.");
        }

        var existeContaPai = await dbContext.ContasGerenciais.AnyAsync(x => x.Id == contaPaiId.Value, cancellationToken);

        if (!existeContaPai)
        {
            throw ValidationExceptionFactory.Create("ContaPaiId", "Conta pai não encontrada.");
        }

        var proximaContaPai = await dbContext.ContasGerenciais
            .Where(x => x.Id == contaPaiId.Value)
            .Select(x => x.ContaPaiId)
            .SingleOrDefaultAsync(cancellationToken);

        while (proximaContaPai.HasValue)
        {
            if (contaId.HasValue && proximaContaPai.Value == contaId.Value)
            {
                throw ValidationExceptionFactory.Create("ContaPaiId", "A hierarquia informada gera ciclo.");
            }

            proximaContaPai = await dbContext.ContasGerenciais
                .Where(x => x.Id == proximaContaPai.Value)
                .Select(x => x.ContaPaiId)
                .SingleOrDefaultAsync(cancellationToken);
        }
    }

    private async Task<ContaGerencialTipo> ResolverTipoEfetivoAsync(
        ContaGerencialTipo tipoInformado,
        Guid? contaPaiId,
        CancellationToken cancellationToken)
    {
        if (!contaPaiId.HasValue)
        {
            return tipoInformado;
        }

        var tipoContaPai = await dbContext.ContasGerenciais.AsNoTracking()
            .Where(x => x.Id == contaPaiId.Value)
            .Select(x => x.Tipo)
            .SingleAsync(cancellationToken);

        return MapearTipo(tipoContaPai);
    }

    private async Task ValidarPadraoRecebimentoFaturaAsync(
        Guid? contaId,
        ContaGerencialTipo tipo,
        bool ehPadraoRecebimentoFaturaCartao,
        CancellationToken cancellationToken)
    {
        if (!ehPadraoRecebimentoFaturaCartao)
        {
            return;
        }

        if (tipo != ContaGerencialTipo.Receita)
        {
            throw ValidationExceptionFactory.Create(
                "EhPadraoRecebimentoFaturaCartao",
                "Somente contas gerenciais de receita podem ser marcadas como padrão de recebimento de fatura.");
        }

        var existeOutraContaPadrao = await dbContext.ContasGerenciais
            .AnyAsync(
                x => x.EhPadraoRecebimentoFaturaCartao &&
                     (!contaId.HasValue || x.Id != contaId.Value),
                cancellationToken);

        if (existeOutraContaPadrao)
        {
            throw ValidationExceptionFactory.Create(
                "EhPadraoRecebimentoFaturaCartao",
                "Já existe uma conta gerencial padrão para recebimento de fatura.");
        }
    }

    private async Task ValidarContaContrariaAsync(
        Guid? contaId,
        Guid? contaContrariaId,
        TipoContaGerencial tipoAtual,
        CancellationToken cancellationToken)
    {
        if (!contaContrariaId.HasValue)
        {
            return;
        }

        if (contaId.HasValue && contaContrariaId.Value == contaId.Value)
        {
            throw ValidationExceptionFactory.Create("ContaGerencialContrariaId", "Conta contrária não pode ser a própria conta.");
        }

        var contaContraria = await dbContext.ContasGerenciais.AsNoTracking()
            .Where(x => x.Id == contaContrariaId.Value)
            .Select(x => new { x.Tipo })
            .SingleOrDefaultAsync(cancellationToken);

        if (contaContraria is null)
        {
            throw ValidationExceptionFactory.Create("ContaGerencialContrariaId", "Conta gerencial contrária não encontrada.");
        }

        var tipoEsperado = tipoAtual == TipoContaGerencial.Despesa
            ? TipoContaGerencial.Receita
            : TipoContaGerencial.Despesa;

        if (contaContraria.Tipo != tipoEsperado)
        {
            var tipoEsperadoNome = tipoEsperado == TipoContaGerencial.Receita ? "Receita" : "Despesa";
            throw ValidationExceptionFactory.Create(
                "ContaGerencialContrariaId",
                $"A conta contrária deve ser do tipo {tipoEsperadoNome}.");
        }
    }

    private async Task ValidarMembroPadraoAsync(Guid? membroPadraoId, CancellationToken cancellationToken)
    {
        if (!membroPadraoId.HasValue)
        {
            return;
        }

        var existeMembroPadrao = await dbContext.Pessoas
            .AnyAsync(x => x.Id == membroPadraoId.Value, cancellationToken);

        if (!existeMembroPadrao)
        {
            throw ValidationExceptionFactory.Create("MembroPadraoId", "Membro padrão não encontrado.");
        }
    }

    private static Exception ConverterParaValidacao(ArgumentException exception)
    {
        var campo = exception.ParamName switch
        {
            "descricao" => "Descricao",
            "contaPaiId" => "ContaPaiId",
            "ehPadraoRecebimentoFaturaCartao" => "EhPadraoRecebimentoFaturaCartao",
            "membroPadraoId" => "MembroPadraoId",
            "contaGerencialContrariaId" => "ContaGerencialContrariaId",
            _ => "Request"
        };

        return ValidationExceptionFactory.Create(campo, exception.Message);
    }

    private static TipoContaGerencial MapearTipo(ContaGerencialTipo tipo)
    {
        return tipo switch
        {
            ContaGerencialTipo.Receita => TipoContaGerencial.Receita,
            ContaGerencialTipo.Despesa => TipoContaGerencial.Despesa,
            // LOG-31: valor fora do enum vindo da query string/corpo é erro de validação (400), não 500.
            _ => throw ValidationExceptionFactory.Create("Tipo", "Tipo de conta gerencial inválido.")
        };
    }

    private static ContaGerencialTipo MapearTipo(TipoContaGerencial tipo)
    {
        return tipo switch
        {
            TipoContaGerencial.Receita => ContaGerencialTipo.Receita,
            TipoContaGerencial.Despesa => ContaGerencialTipo.Despesa,
            _ => throw new ArgumentOutOfRangeException(nameof(tipo))
        };
    }
}
