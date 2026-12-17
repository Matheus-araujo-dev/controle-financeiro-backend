using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Application.Common.Extensions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Common;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using DomainOrigemLancamento = ControleFinanceiro.Domain.Financeiro.OrigemLancamento;
using DomainTipoPeriodicidade = ControleFinanceiro.Domain.Financeiro.TipoPeriodicidadeRecorrencia;
using DomainTipoDia = ControleFinanceiro.Domain.Financeiro.TipoDiaRecorrencia;

namespace ControleFinanceiro.Application.Financeiro.Recorrencias;

public sealed class RecorrenciaAppService(
    IAppDbContext dbContext,
    IContaPagarRecorrenciaService contaPagarRecorrenciaService,
    IContaReceberRecorrenciaService contaReceberRecorrenciaService,
    ILogger<RecorrenciaAppService> logger,
    IClock clock,
    IAtomicOperation atomico)
{
    private Task<DateOnly> HorizonteDaFamiliaAsync(DateOnly referencia, CancellationToken cancellationToken) =>
        HorizonteRecorrencia.LimiteDaFamiliaAsync(dbContext, referencia, cancellationToken);

    public async Task<GerarOcorrenciasResultResponse> GerarOcorrenciasRecorrentesNoMesAsync(DateOnly dataReferencia, CancellationToken cancellationToken)
    {
        var ateData = await HorizonteDaFamiliaAsync(dataReferencia, cancellationToken);
        logger.LogInformation(
            "Iniciando geração automática de recorrências — referência {Data}, horizonte até {AteData}.",
            dataReferencia, ateData);

        var encerraveis = await dbContext.RegrasRecorrencia
            .Where(x => !x.Encerrada && x.DataFim.HasValue && x.DataFim <= dataReferencia)
            .ToArrayAsync(cancellationToken);
        foreach (var regra in encerraveis) regra.Encerrar(regra.DataFim!.Value);
        await dbContext.SaveChangesAsync(cancellationToken);

        var regrasAtivas = await dbContext.RegrasRecorrencia
            .Where(x => x.Ativa)
            .ToArrayAsync(cancellationToken);

        logger.LogInformation("Regras ativas encontradas: {Total}.", regrasAtivas.Length);

        int totalProcessadas = 0;
        int totalGeradas = 0;
        int totalErros = 0;

        foreach (var regra in regrasAtivas)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (regra.FamiliaId != Guid.Empty)
                {
                    dbContext.DefinirFamiliaCorrente(regra.FamiliaId);
                }

                int geradas;
                if (regra.TipoLancamento == Domain.Financeiro.TipoLancamentoRecorrencia.ContaPagar)
                {
                    geradas = await contaPagarRecorrenciaService.GerarPorRegraAsync(regra, ateData, cancellationToken, dataReferencia);
                }
                else
                {
                    geradas = await contaReceberRecorrenciaService.GerarPorRegraAsync(regra, ateData, cancellationToken);
                }

                if (geradas > 0)
                    logger.LogInformation("Regra {RegraId}: {Geradas} ocorrência(s) gerada(s).", regra.Id, geradas);

                totalGeradas += geradas;
                totalProcessadas++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                totalErros++;
                logger.LogError(ex, "Erro ao gerar ocorrências para a regra {RegraId} (família {FamiliaId}).", regra.Id, regra.FamiliaId);
                // Entidades com falha ficam no change tracker; limpar para não contaminar iterações seguintes.
                dbContext.LimparChangeTracker();
            }
        }

        logger.LogInformation(
            "Geração automática concluída. Processadas: {Processadas}, Geradas: {Geradas}, Erros: {Erros}.",
            totalProcessadas, totalGeradas, totalErros);

        return new GerarOcorrenciasResultResponse(regrasAtivas.Length, totalProcessadas, totalGeradas, totalErros);
    }

    public async Task<RecorrenciaListResponse> ListarAsync(RecorrenciaListQueryRequest query, CancellationToken cancellationToken)
    {
        var tipo = query.Tipo?.Trim();
        var incluiPagar = !string.Equals(tipo, "Receber", StringComparison.OrdinalIgnoreCase);
        var incluiReceber = !string.Equals(tipo, "Pagar", StringComparison.OrdinalIgnoreCase);
        var termo = string.IsNullOrWhiteSpace(query.Search) ? null : PadraoLike.Contem(query.Search);

        var rows = new List<RecorrenciaRow>();
        if (incluiPagar)
        {
            rows.AddRange(await ConsultarOrigensPagarAsync(query, termo, cancellationToken));
        }

        if (incluiReceber)
        {
            rows.AddRange(await ConsultarOrigensReceberAsync(query, termo, cancellationToken));
        }

        // Valor, descrição e pessoas vêm do modelo da regra (de onde nascem as próximas ocorrências).
        rows = (await AplicarModeloAsync(rows, cancellationToken)).ToList();

        if (incluiReceber)
        {
            rows.AddRange(await ConsultarReembolsosRecorrentesAsync(query, cancellationToken));
        }

        var ordenadas = ((query.SortBy ?? string.Empty).ToLowerInvariant() switch
        {
            "descricao" => Ordenar(rows, query, x => x.Descricao),
            "pessoanome" => Ordenar(rows, query, x => x.PessoaPrincipalNome),
            "valorliquido" => Ordenar(rows, query, x => x.ValorLiquido),
            "diaordemmensal" => Ordenar(rows, query, x => x.DiaOrdemMensal),
            "datainicio" => Ordenar(rows, query, x => x.DataInicio),
            "ativa" => Ordenar(rows, query, x => x.Ativa),
            _ => Ordenar(rows, query, x => x.DataInicio)
        }).ToArray();

        var totalItems = ordenadas.Length;
        var valorTotal = ordenadas.Sum(r => r.ValorLiquido);
        var page = query.NormalizedPage;
        var pageSize = query.NormalizedPageSize;
        var totalPages = totalItems == 0 ? 0 : (int)Math.Ceiling(totalItems / (double)pageSize);

        var items = await ComReembolsoRecorrenteAsync(ordenadas
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(MapearRow)
            .ToArray(), cancellationToken);

        return new RecorrenciaListResponse(
            items,
            page,
            pageSize,
            totalItems,
            totalPages,
            new RecorrenciaListSummaryResponse(
                totalItems,
                decimal.Round(valorTotal, 2, MidpointRounding.AwayFromZero)));
    }

    public Task<RecorrenciaListResponse> ListarAtivasAsync(CancellationToken cancellationToken) =>
        ListarAsync(new RecorrenciaListQueryRequest { Ativa = true }, cancellationToken);

    public async Task<RecorrenciaListItemResponse?> ObterAsync(Guid id, CancellationToken cancellationToken)
    {
        var pagar = await (
            from regra in dbContext.RegrasRecorrencia.AsNoTracking()
            where regra.Id == id
            join conta in dbContext.ContasPagar.AsNoTracking()
                on regra.Id equals conta.RegraRecorrenciaId
            where conta.Origem != DomainOrigemLancamento.Recorrencia
            join recebedor in dbContext.Pessoas.AsNoTracking() on conta.RecebedorId equals recebedor.Id
            join pagador in dbContext.Pessoas.AsNoTracking() on conta.PagadorId equals pagador.Id into pagadores
            from pagador in pagadores.DefaultIfEmpty()
            orderby conta.CreatedAtUtc
            select new RecorrenciaRow(
                regra.Id, regra.TipoPeriodicidade, regra.TipoDia, regra.DiaOrdemMensal,
                regra.DataInicio, regra.DataFim, regra.Ativa, regra.Encerrada, regra.PermiteEdicaoOcorrenciaIndividual, regra.Observacao,
                "ContaPagar", conta.Id, conta.Descricao, conta.ValorLiquido,
                recebedor.Nome, pagador.Nome, conta.RecebedorId, conta.PagadorId)
            {
                TemplateJson = regra.TemplateJson
            }
        ).FirstOrDefaultAsync(cancellationToken);

        if (pagar != null)
            return (await ComReembolsoRecorrenteAsync([MapearRow((await AplicarModeloAsync([pagar], cancellationToken))[0])], cancellationToken))[0];

        var receber = await (
            from regra in dbContext.RegrasRecorrencia.AsNoTracking()
            where regra.Id == id
            join conta in dbContext.ContasReceber.AsNoTracking()
                on regra.Id equals conta.RegraRecorrenciaId
            where conta.Origem != DomainOrigemLancamento.Recorrencia
            join pagador in dbContext.Pessoas.AsNoTracking() on conta.PagadorId equals pagador.Id
            join recebedor in dbContext.Pessoas.AsNoTracking() on conta.RecebedorId equals recebedor.Id into recebedores
            from recebedor in recebedores.DefaultIfEmpty()
            orderby conta.CreatedAtUtc
            select new RecorrenciaRow(
                regra.Id, regra.TipoPeriodicidade, regra.TipoDia, regra.DiaOrdemMensal,
                regra.DataInicio, regra.DataFim, regra.Ativa, regra.Encerrada, regra.PermiteEdicaoOcorrenciaIndividual, regra.Observacao,
                "ContaReceber", conta.Id, conta.Descricao, conta.ValorLiquido,
                pagador.Nome, recebedor.Nome, conta.PagadorId, conta.RecebedorId)
            {
                TemplateJson = regra.TemplateJson
            }
        ).FirstOrDefaultAsync(cancellationToken);

        return receber != null ? MapearRow((await AplicarModeloAsync([receber], cancellationToken))[0]) : null;
    }

    public async Task<RecorrenciaListItemResponse> PausarAsync(Guid id, CancellationToken cancellationToken)
    {
        var regra = await dbContext.RegrasRecorrencia
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("Recorrência não encontrada.");

        regra.Pausar();

        var hoje = DataReferencia.Hoje(clock);
        await contaPagarRecorrenciaService.CancelarFuturasNaoPagasAsync(regra.Id, hoje, cancellationToken);
        await contaReceberRecorrenciaService.CancelarFuturasNaoPagasAsync(regra.Id, hoje, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        return await ObterAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException("Recorrência não encontrada.");
    }

    /// <summary>R2-BE-41: reativar as contas e gerar as ocorrências novas é uma operação só.</summary>
    public Task<RecorrenciaListItemResponse> RetomarAsync(Guid id, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(() => RetomarNaTransacaoAsync(id, cancellationToken), cancellationToken);

    private async Task<RecorrenciaListItemResponse> RetomarNaTransacaoAsync(Guid id, CancellationToken cancellationToken)
    {
        var regra = await dbContext.RegrasRecorrencia
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("Recorrência não encontrada.");

        var hoje = DataReferencia.Hoje(clock);
        if (regra.Encerrada || (regra.DataFim.HasValue && regra.DataFim.Value <= hoje))
            throw ControleFinanceiro.Application.Common.Validation.ValidationExceptionFactory.Create("Recorrencia", "Recorrência encerrada não pode ser retomada.");
        regra.Retomar(hoje);
        var inicioMes = new DateOnly(hoje.Year, hoje.Month, 1);
        var pagar = await dbContext.ContasPagar.Where(x => x.RegraRecorrenciaId == id && x.CanceladaPorPausaRecorrencia && x.DataVencimento >= inicioMes).ToArrayAsync(cancellationToken);
        foreach (var conta in pagar) conta.RetomarAposPausaRecorrencia();
        // Reembolsos cancelados pela pausa voltam com a ocorrência deles.
        var pagarIds = pagar.Select(x => x.Id).ToArray();
        var reembolsos = await dbContext.ContasReceber
            .Where(x => x.ContaVinculadaId != null && pagarIds.Contains(x.ContaVinculadaId.Value) && x.CanceladaPorPausaRecorrencia)
            .ToArrayAsync(cancellationToken);
        foreach (var conta in reembolsos) conta.RetomarAposPausaRecorrencia();
        var receber = await dbContext.ContasReceber.Where(x => x.RegraRecorrenciaId == id && x.CanceladaPorPausaRecorrencia && x.DataVencimento >= inicioMes).ToArrayAsync(cancellationToken);
        foreach (var conta in receber) conta.RetomarAposPausaRecorrencia();
        await dbContext.SaveChangesAsync(cancellationToken);

        var ateData = await HorizonteDaFamiliaAsync(hoje, cancellationToken);
        if (regra.TipoLancamento == Domain.Financeiro.TipoLancamentoRecorrencia.ContaPagar)
        {
            await contaPagarRecorrenciaService.GerarPorRegraAsync(regra, ateData, cancellationToken);
        }
        else
        {
            await contaReceberRecorrenciaService.GerarPorRegraAsync(regra, ateData, cancellationToken);
        }

        return await ObterAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException("Recorrência não encontrada.");
    }

    public async Task<RecorrenciaListItemResponse> EncerrarAsync(Guid id, CancellationToken cancellationToken)
    {
        var regra = await dbContext.RegrasRecorrencia.FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("Recorrência não encontrada.");
        if (regra.Ativa) throw ControleFinanceiro.Application.Common.Validation.ValidationExceptionFactory.Create("Recorrencia", "Pause a recorrência antes de encerrá-la.");
        if (!regra.Encerrada)
        {
            var hoje = DataReferencia.Hoje(clock);
            regra.Encerrar(hoje < regra.DataInicio ? regra.DataInicio : hoje);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        return await ObterAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException("Recorrência não encontrada.");
    }

    /// <summary>
    /// Encerra com data fim escolhida, pelo mesmo caminho da API do lançamento de origem
    /// (<c>encerrar-recorrencia</c>): ocorrências não liquidadas depois da data fim são
    /// canceladas; as até a data fim ficam. Diferente do encerrar sem data, não pausa
    /// antes — pausar cancelaria também as ocorrências entre hoje e uma data fim futura.
    /// </summary>
    public async Task<RecorrenciaListItemResponse> EncerrarComDataFimAsync(
        Guid id, DateOnly dataFim, CancellationToken cancellationToken)
    {
        var atual = await ObterAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException("Recorrência não encontrada.");
        if (atual.Encerrada)
            throw ControleFinanceiro.Application.Common.Validation.ValidationExceptionFactory.Create(
                "Recorrencia", "Recorrência já está encerrada.");
        if (dataFim < atual.DataInicio)
            throw ControleFinanceiro.Application.Common.Validation.ValidationExceptionFactory.Create(
                "dataFim", "Data fim deve ser maior ou igual à data de início da recorrência.");

        if (atual.ContaOrigemTipo == "ContaPagar")
            await contaPagarRecorrenciaService.EncerrarRecorrenciaAsync(
                atual.ContaOrigemId, new EncerrarRecorrenciaRequest(dataFim), cancellationToken);
        else
            await contaReceberRecorrenciaService.EncerrarRecorrenciaAsync(
                atual.ContaOrigemId, new EncerrarRecorrenciaRequest(dataFim), cancellationToken);

        return await ObterAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException("Recorrência não encontrada.");
    }

    /// <summary>
    /// Gera as ocorrências de uma regra até <paramref name="ateData"/>, pelo mesmo caminho
    /// da API do lançamento de origem (<c>gerar-ocorrencias</c>, com o teto de geração
    /// manual). Devolve quantas ocorrências novas foram criadas.
    /// </summary>
    public async Task<int> GerarOcorrenciasAsync(Guid id, DateOnly ateData, CancellationToken cancellationToken)
    {
        var atual = await ObterAsync(id, cancellationToken)
            ?? throw new KeyNotFoundException("Recorrência não encontrada.");
        var antes = await ContarOcorrenciasAsync(id, atual.ContaOrigemTipo, cancellationToken);

        if (atual.ContaOrigemTipo == "ContaPagar")
            await contaPagarRecorrenciaService.GerarOcorrenciasAsync(
                atual.ContaOrigemId, new GerarOcorrenciasRecorrenciaRequest(ateData), cancellationToken);
        else
            await contaReceberRecorrenciaService.GerarOcorrenciasAsync(
                atual.ContaOrigemId, new GerarOcorrenciasRecorrenciaRequest(ateData), cancellationToken);

        return await ContarOcorrenciasAsync(id, atual.ContaOrigemTipo, cancellationToken) - antes;
    }

    /// <summary>Recorrência de despesa com reembolso recorrente mostra o modelo dele (tela de recorrências).</summary>
    private async Task<RecorrenciaListItemResponse[]> ComReembolsoRecorrenteAsync(
        RecorrenciaListItemResponse[] itens, CancellationToken cancellationToken)
    {
        var ids = itens.Where(x => x.ContaOrigemTipo == "ContaPagar").Select(x => x.Id).ToArray();
        if (ids.Length == 0) return itens;
        var grupos = await dbContext.RegrasRecorrencia.AsNoTracking()
            .Where(x => ids.Contains(x.Id) && x.GrupoReembolsoRecorrenteId != null)
            .ToDictionaryAsync(x => x.Id, x => x.GrupoReembolsoRecorrenteId!.Value, cancellationToken);
        if (grupos.Count == 0) return itens;
        var resultado = new RecorrenciaListItemResponse[itens.Length];
        for (var i = 0; i < itens.Length; i++)
        {
            resultado[i] = grupos.TryGetValue(itens[i].Id, out var grupo)
                ? itens[i] with
                {
                    ReembolsoRecorrente = await Reembolsos.ReembolsoAppService.ObterInfoRecorrenteAsync(dbContext, grupo, cancellationToken)
                }
                : itens[i];
        }
        return resultado;
    }

    /// <summary>
    /// Reembolsos recorrentes entram no mapa como receita (um item por despesa com modelo), ligados à
    /// recorrência da despesa de origem. Mesmos filtros das demais (busca, situação, início).
    /// </summary>
    private async Task<List<RecorrenciaRow>> ConsultarReembolsosRecorrentesAsync(
        RecorrenciaListQueryRequest query, CancellationToken cancellationToken)
    {
        var itens = await Reembolsos.ReembolsoRecorrenteVisao.ListarAsync(dbContext, cancellationToken);
        var busca = query.Search?.Trim();
        return itens
            .Select(ParaRow)
            .Where(r => string.IsNullOrEmpty(busca)
                        || r.Descricao.Contains(busca, StringComparison.CurrentCultureIgnoreCase)
                        || r.PessoaPrincipalNome.Contains(busca, StringComparison.CurrentCultureIgnoreCase)
                        || (r.PessoaSecundariaNome?.Contains(busca, StringComparison.CurrentCultureIgnoreCase) ?? false)
                        || (r.RecorrenciaDespesaDescricao?.Contains(busca, StringComparison.CurrentCultureIgnoreCase) ?? false))
            .Where(r => query.Ativa == null || r.Ativa == query.Ativa)
            .Where(r => query.DataReferenciaInicial == null || r.DataInicio >= query.DataReferenciaInicial)
            .Where(r => query.DataReferenciaFinal == null || r.DataInicio <= query.DataReferenciaFinal)
            .ToList();
    }

    internal static RecorrenciaRow ParaRow(Reembolsos.ReembolsoRecorrenteVisao.Item item)
    {
        var m = item.Modelo;
        var competencia = DateOnly.ParseExact(m.CompetenciaInicial + "-01", "yyyy-MM-dd");
        return new RecorrenciaRow(
            item.GrupoReembolsoId, DomainTipoPeriodicidade.Mensal, DomainTipoDia.DiaFixo, m.DiaVencimento,
            item.DataInicio ?? competencia, item.DataFim, item.Ativa, item.Encerrada, true, null,
            Reembolsos.ReembolsoRecorrenteVisao.ContaOrigemTipo,
            item.ProximaContaEmAbertoId ?? item.Ocorrencias.FirstOrDefault()?.ContaReceberId ?? Guid.Empty,
            m.Descricao, m.ValorTotal,
            string.Join(", ", m.PagadoresNomes.Where(n => n.Length > 0)), m.RecebedorNome,
            m.PagadoresIds.FirstOrDefault(), m.RecebedorId)
        {
            GrupoReembolsoId = item.GrupoReembolsoId,
            RecorrenciaDespesaId = item.RegraId,
            RecorrenciaDespesaDescricao = item.DespesaDescricao
        };
    }

    private Task<int> ContarOcorrenciasAsync(Guid regraId, string contaOrigemTipo, CancellationToken cancellationToken) =>
        contaOrigemTipo == "ContaPagar"
            ? dbContext.ContasPagar.CountAsync(x => x.RegraRecorrenciaId == regraId, cancellationToken)
            : dbContext.ContasReceber.CountAsync(x => x.RegraRecorrenciaId == regraId, cancellationToken);

    private Task<List<RecorrenciaRow>> ConsultarOrigensPagarAsync(
        RecorrenciaListQueryRequest query, string? termo, CancellationToken cancellationToken)
    {
        var ativa = query.Ativa;
        var dataInicial = query.DataReferenciaInicial;
        var dataFinal = query.DataReferenciaFinal;

        var consulta =
            from conta in dbContext.ContasPagar.AsNoTracking()
            where conta.RegraRecorrenciaId.HasValue
                  && conta.Origem != DomainOrigemLancamento.Recorrencia
                  && !dbContext.ContasPagar.Any(outra =>
                      outra.RegraRecorrenciaId == conta.RegraRecorrenciaId
                      && outra.Origem != DomainOrigemLancamento.Recorrencia
                      && outra.CreatedAtUtc < conta.CreatedAtUtc)
            join regra in dbContext.RegrasRecorrencia.AsNoTracking() on conta.RegraRecorrenciaId!.Value equals regra.Id
            join recebedor in dbContext.Pessoas.AsNoTracking() on conta.RecebedorId equals recebedor.Id
            join pagador in dbContext.Pessoas.AsNoTracking() on conta.PagadorId equals pagador.Id into pagadores
            from pagador in pagadores.DefaultIfEmpty()
            where (termo == null
                       || EF.Functions.Like(conta.Descricao.ToLower(), termo, PadraoLike.Escape)
                       || EF.Functions.Like(recebedor.Nome.ToLower(), termo, PadraoLike.Escape)
                       || (pagador != null && EF.Functions.Like(pagador.Nome.ToLower(), termo, PadraoLike.Escape)))
                  && (ativa == null || regra.Ativa == ativa)
                  && (dataInicial == null || regra.DataInicio >= dataInicial)
                  && (dataFinal == null || regra.DataInicio <= dataFinal)
            select new RecorrenciaRow(
                regra.Id, regra.TipoPeriodicidade, regra.TipoDia, regra.DiaOrdemMensal,
                regra.DataInicio, regra.DataFim, regra.Ativa, regra.Encerrada, regra.PermiteEdicaoOcorrenciaIndividual, regra.Observacao,
                "ContaPagar", conta.Id, conta.Descricao, conta.ValorLiquido,
                recebedor.Nome, pagador.Nome, conta.RecebedorId, conta.PagadorId)
            {
                TemplateJson = regra.TemplateJson
            };

        return consulta.ToListAsync(cancellationToken);
    }

    private Task<List<RecorrenciaRow>> ConsultarOrigensReceberAsync(
        RecorrenciaListQueryRequest query, string? termo, CancellationToken cancellationToken)
    {
        var ativa = query.Ativa;
        var dataInicial = query.DataReferenciaInicial;
        var dataFinal = query.DataReferenciaFinal;

        var consulta =
            from conta in dbContext.ContasReceber.AsNoTracking()
            where conta.RegraRecorrenciaId.HasValue
                  && conta.Origem != DomainOrigemLancamento.Recorrencia
                  && !dbContext.ContasReceber.Any(outra =>
                      outra.RegraRecorrenciaId == conta.RegraRecorrenciaId
                      && outra.Origem != DomainOrigemLancamento.Recorrencia
                      && outra.CreatedAtUtc < conta.CreatedAtUtc)
            join regra in dbContext.RegrasRecorrencia.AsNoTracking() on conta.RegraRecorrenciaId!.Value equals regra.Id
            join pagador in dbContext.Pessoas.AsNoTracking() on conta.PagadorId equals pagador.Id
            join recebedor in dbContext.Pessoas.AsNoTracking() on conta.RecebedorId equals recebedor.Id into recebedores
            from recebedor in recebedores.DefaultIfEmpty()
            where (termo == null
                       || EF.Functions.Like(conta.Descricao.ToLower(), termo, PadraoLike.Escape)
                       || EF.Functions.Like(pagador.Nome.ToLower(), termo, PadraoLike.Escape)
                       || (recebedor != null && EF.Functions.Like(recebedor.Nome.ToLower(), termo, PadraoLike.Escape)))
                  && (ativa == null || regra.Ativa == ativa)
                  && (dataInicial == null || regra.DataInicio >= dataInicial)
                  && (dataFinal == null || regra.DataInicio <= dataFinal)
            select new RecorrenciaRow(
                regra.Id, regra.TipoPeriodicidade, regra.TipoDia, regra.DiaOrdemMensal,
                regra.DataInicio, regra.DataFim, regra.Ativa, regra.Encerrada, regra.PermiteEdicaoOcorrenciaIndividual, regra.Observacao,
                "ContaReceber", conta.Id, conta.Descricao, conta.ValorLiquido,
                pagador.Nome, recebedor.Nome, conta.PagadorId, conta.RecebedorId)
            {
                TemplateJson = regra.TemplateJson
            };

        return consulta.ToListAsync(cancellationToken);
    }

    private static IEnumerable<RecorrenciaRow> Ordenar<TKey>(
        IEnumerable<RecorrenciaRow> rows,
        RecorrenciaListQueryRequest query,
        Func<RecorrenciaRow, TKey> keySelector)
    {
        return query.SortDirection == SortDirection.Desc
            ? rows.OrderByDescending(keySelector).ThenByDescending(x => x.Descricao)
            : rows.OrderBy(keySelector).ThenBy(x => x.Descricao);
    }

    private static RecorrenciaListItemResponse MapearRow(RecorrenciaRow row)
    {
        return new RecorrenciaListItemResponse(
            row.Id,
            (TipoPeriodicidadeRecorrencia)row.TipoPeriodicidade,
            (TipoDiaRecorrencia)row.TipoDia,
            row.DiaOrdemMensal,
            row.DataInicio,
            row.DataFim,
            row.Ativa,
            row.PermiteEdicaoOcorrenciaIndividual,
            row.Observacao,
            row.ContaOrigemTipo,
            row.ContaOrigemId,
            row.Descricao,
            row.ValorLiquido,
            row.PessoaPrincipalNome,
            row.PessoaSecundariaNome,
            row.Encerrada,
            row.PessoaPrincipalId,
            row.PessoaSecundariaId,
            GrupoReembolsoId: row.GrupoReembolsoId,
            RecorrenciaDespesaId: row.RecorrenciaDespesaId,
            RecorrenciaDespesaDescricao: row.RecorrenciaDespesaDescricao,
            SemResponsavel: row.SemResponsavel);
    }

    /// <summary>
    /// Troca os dados da conta de origem pelos do modelo da regra (TemplateJson): valor líquido, descrição,
    /// pessoa e responsável. Editar uma ocorrência com "esta e as futuras" atualiza o modelo; a conta de
    /// origem (às vezes já liquidada) fica com o valor antigo, e a tela mostrava esse valor velho.
    /// Também marca as recorrências sem membro responsável.
    /// </summary>
    internal async Task<IReadOnlyList<RecorrenciaRow>> AplicarModeloAsync(
        IReadOnlyList<RecorrenciaRow> rows, CancellationToken cancellationToken)
    {
        var modelos = rows.ToDictionary(r => r, r => ModeloRecorrencia.Ler(r.TemplateJson));
        var ids = modelos.Values.Where(m => m is not null)
            .SelectMany(m => new[] { m!.PagadorId, m.RecebedorId })
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
        var nomes = ids.Length == 0
            ? new Dictionary<Guid, string>()
            : await dbContext.Pessoas.AsNoTracking().Where(p => ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Nome, cancellationToken);

        return rows.Select(row =>
        {
            var modelo = modelos[row];
            if (modelo is null)
                return row with { SemResponsavel = row.PessoaSecundariaId is null };
            var pagar = row.ContaOrigemTipo == "ContaPagar";
            var principalId = pagar ? modelo.RecebedorId : modelo.PagadorId;
            var responsavelId = pagar ? modelo.PagadorId : modelo.RecebedorId;
            return row with
            {
                Descricao = string.IsNullOrWhiteSpace(modelo.Descricao) ? row.Descricao : modelo.Descricao,
                ValorLiquido = modelo.ValorLiquido > 0 ? modelo.ValorLiquido : row.ValorLiquido,
                PessoaPrincipalId = principalId ?? row.PessoaPrincipalId,
                PessoaPrincipalNome = principalId is { } p && nomes.TryGetValue(p, out var np) ? np : row.PessoaPrincipalNome,
                PessoaSecundariaId = responsavelId,
                PessoaSecundariaNome = responsavelId is { } r && nomes.TryGetValue(r, out var nr) ? nr : null,
                SemResponsavel = responsavelId is null
            };
        }).ToArray();
    }

    internal sealed record RecorrenciaRow(
        Guid Id,
        DomainTipoPeriodicidade TipoPeriodicidade,
        DomainTipoDia TipoDia,
        int DiaOrdemMensal,
        DateOnly DataInicio,
        DateOnly? DataFim,
        bool Ativa,
        bool Encerrada,
        bool PermiteEdicaoOcorrenciaIndividual,
        string? Observacao,
        string ContaOrigemTipo,
        Guid ContaOrigemId,
        string Descricao,
        decimal ValorLiquido,
        string PessoaPrincipalNome,
        string? PessoaSecundariaNome,
        Guid PessoaPrincipalId,
        Guid? PessoaSecundariaId)
    {
        public Guid? GrupoReembolsoId { get; init; }
        public string? TemplateJson { get; init; }
        public bool SemResponsavel { get; init; }
        public Guid? RecorrenciaDespesaId { get; init; }
        public string? RecorrenciaDespesaDescricao { get; init; }
    }

    private static readonly Guid[] StatusEmAberto =
    [
        Domain.Financeiro.StatusConta.PendenteId,
        Domain.Financeiro.StatusConta.VencidaId,
        Domain.Financeiro.StatusConta.FuturoId,
        Domain.Financeiro.StatusConta.ParcialId
    ];

    /// <summary>
    /// Códigos de pagamento por competência de uma recorrência de conta a pagar: uma linha por mês
    /// já gerado (com a ocorrência) e por mês que só tem código guardado na regra.
    /// </summary>
    public async Task<CodigosPagamentoRecorrenciaResponse> ObterCodigosPagamentoAsync(
        Guid id, CancellationToken cancellationToken, int ocorrenciasAtualizadas = 0)
    {
        var regra = await ObterRegraContaPagarAsync(id, asNoTracking: true, cancellationToken);
        var ocorrencias = await (
            from conta in dbContext.ContasPagar.AsNoTracking()
            join status in dbContext.StatusContas.AsNoTracking() on conta.StatusContaId equals status.Id
            where conta.RegraRecorrenciaId == id
            select new
            {
                conta.Id, conta.DataVencimento, conta.CompetenciaRecorrencia, conta.ValorLiquido,
                StatusCodigo = status.Codigo, conta.StatusContaId, conta.CodigoPagamento, conta.TipoCodigoPagamento
            }).ToArrayAsync(cancellationToken);
        var codigos = regra.CodigosPagamento;
        var hoje = DataReferencia.Hoje(clock);
        var linhas = ocorrencias
            .GroupBy(x => Domain.Financeiro.RegraRecorrencia.ChaveCompetencia(x.CompetenciaRecorrencia ?? x.DataVencimento))
            .Select(g =>
            {
                var conta = g.OrderBy(x => x.StatusContaId == Domain.Financeiro.StatusConta.CanceladaId).ThenBy(x => x.DataVencimento).First();
                var codigo = codigos.GetValueOrDefault(g.Key);
                var statusCodigo = conta.StatusCodigo == "PENDENTE" && conta.DataVencimento < hoje ? "VENCIDA" : conta.StatusCodigo;
                return new CodigoPagamentoCompetenciaResponse(
                    g.Key, codigo, TipoDoCodigo(codigo), conta.Id, conta.DataVencimento, conta.ValorLiquido,
                    statusCodigo, conta.CodigoPagamento);
            })
            .ToList();
        var mesesComConta = linhas.Select(x => x.Competencia).ToHashSet(StringComparer.Ordinal);
        linhas.AddRange(codigos
            .Where(x => !mesesComConta.Contains(x.Key))
            .Select(x => new CodigoPagamentoCompetenciaResponse(x.Key, x.Value, TipoDoCodigo(x.Value), null, null, null, null, null)));
        return new CodigosPagamentoRecorrenciaResponse(
            id, linhas.OrderBy(x => x.Competencia, StringComparer.Ordinal).ToArray(), ocorrenciasAtualizadas);
    }

    /// <summary>
    /// Grava os códigos por competência na regra e leva cada código para a ocorrência em aberto já
    /// gerada daquela competência; as ocorrências geradas depois nascem com o código.
    /// </summary>
    public Task<CodigosPagamentoRecorrenciaResponse> DefinirCodigosPagamentoAsync(
        Guid id, DefinirCodigosPagamentoRecorrenciaRequest request, CancellationToken cancellationToken) =>
        atomico.ExecutarAsync(async () =>
        {
            var regra = await ObterRegraContaPagarAsync(id, asNoTracking: false, cancellationToken);
            var itens = request.Itens ?? [];
            var definicoes = new List<(DateOnly Competencia, Domain.Financeiro.CodigoPagamento? Codigo)>();
            var indice = 0;
            foreach (var item in itens)
            {
                if (!DateOnly.TryParseExact((item.Competencia ?? string.Empty).Trim() + "-01", "yyyy-MM-dd",
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var competencia))
                    throw ControleFinanceiro.Application.Common.Validation.ValidationExceptionFactory.Create(
                        $"Itens[{indice}].Competencia", $"Competência '{item.Competencia}' inválida: use o formato aaaa-mm.");
                Domain.Financeiro.CodigoPagamento? codigo = null;
                if (!string.IsNullOrWhiteSpace(item.Codigo)
                    && !Domain.Financeiro.CodigoPagamento.TentarAnalisar(item.Codigo, out codigo, out var erro))
                    throw ControleFinanceiro.Application.Common.Validation.ValidationExceptionFactory.Create(
                        $"Itens[{indice}].Codigo", $"{item.Competencia}: {erro}");
                definicoes.Add((competencia, codigo));
                indice++;
            }

            var atualizadas = 0;
            foreach (var (competencia, codigo) in definicoes)
            {
                regra.DefinirCodigoPagamento(competencia, codigo);
                var fimDoMes = competencia.AddMonths(1).AddDays(-1);
                var contas = await dbContext.ContasPagar
                    .Where(x => x.RegraRecorrenciaId == id
                             && StatusEmAberto.Contains(x.StatusContaId)
                             && (x.CompetenciaRecorrencia == competencia
                                 || (x.CompetenciaRecorrencia == null && x.DataVencimento >= competencia && x.DataVencimento <= fimDoMes)))
                    .ToArrayAsync(cancellationToken);
                foreach (var conta in contas)
                {
                    conta.DefinirCodigoPagamento(codigo);
                    atualizadas++;
                }
            }
            await dbContext.SaveChangesAsync(cancellationToken);
            return await ObterCodigosPagamentoAsync(id, cancellationToken, atualizadas);
        }, cancellationToken);

    private static string? TipoDoCodigo(string? codigo) =>
        codigo is not null && Domain.Financeiro.CodigoPagamento.TentarAnalisar(codigo, out var analisado, out _)
            ? ContasPagar.CodigoPagamentoContaHelper.TipoContrato(analisado!.Tipo)
            : null;

    private async Task<Domain.Financeiro.RegraRecorrencia> ObterRegraContaPagarAsync(
        Guid id, bool asNoTracking, CancellationToken cancellationToken)
    {
        var consulta = asNoTracking ? dbContext.RegrasRecorrencia.AsNoTracking() : dbContext.RegrasRecorrencia;
        var regra = await consulta.FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("Recorrência não encontrada.");
        if (regra.TipoLancamento != Domain.Financeiro.TipoLancamentoRecorrencia.ContaPagar)
            throw ControleFinanceiro.Application.Common.Validation.ValidationExceptionFactory.Create(
                "Recorrencia", "Códigos de pagamento só existem em recorrências de contas a pagar.");
        return regra;
    }
}
