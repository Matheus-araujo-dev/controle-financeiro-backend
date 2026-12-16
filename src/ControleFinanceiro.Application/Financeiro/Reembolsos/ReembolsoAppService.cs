using ControleFinanceiro.Application.Common.Cache;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using RateioRequest = ControleFinanceiro.Contracts.Financeiro.Common.RateioRequest;

namespace ControleFinanceiro.Application.Financeiro.Reembolsos;

public interface IReembolsoAppService
{
    Task<CriarReembolsoContaPagarResponse> CriarReembolsoContaPagarAsync(
        CriarReembolsoContaPagarRequest request, CancellationToken cancellationToken);

    /// <summary>Sentido inverso: gera contas a pagar a partir de uma conta a receber existente.</summary>
    Task<CriarReembolsoContaReceberResponse> CriarReembolsoContaReceberAsync(
        CriarReembolsoContaReceberRequest request, CancellationToken cancellationToken);

    /// <summary>Cancela as contas geradas pelo reembolso (nos dois sentidos) e libera a origem; null se não existir.</summary>
    Task<CancelarReembolsoResponse?> CancelarReembolsoAsync(Guid grupoReembolsoId, CancellationToken cancellationToken);

    /// <summary>
    /// Backfill: liga um reembolso avulso (de uma ocorrência de despesa recorrente) à recorrência da despesa e
    /// gera os reembolsos que faltam nas ocorrências seguintes. Idempotente; null se o grupo não existir.
    /// </summary>
    Task<CriarReembolsoContaPagarResponse?> AplicarNaRecorrenciaAsync(Guid grupoReembolsoId, CancellationToken cancellationToken);

    /// <summary>Prévia da edição de um reembolso recorrente (o que muda, em quais meses); não grava.</summary>
    Task<PropagacaoReembolsoResponse> PreverPropagacaoAsync(Guid grupoReembolsoId, PropagarReembolsoRecorrenteRequest request, CancellationToken cancellationToken);
    Task<ReembolsoRecorrenteDetalheResponse?> ObterRecorrenteAsync(Guid grupoReembolsoId, CancellationToken cancellationToken);

    /// <summary>Aplica a edição de um reembolso recorrente no escopo pedido (e no modelo, com "EstaEFuturas").</summary>
    Task<PropagacaoReembolsoResponse> PropagarAsync(Guid grupoReembolsoId, PropagarReembolsoRecorrenteRequest request, CancellationToken cancellationToken);

    /// <summary>Grupo do reembolso a partir de qualquer conta dele (a receber ou a pagar) ou da despesa de origem.</summary>
    Task<Guid?> ResolverGrupoPorLancamentoAsync(Guid lancamentoId, CancellationToken cancellationToken);
}

public sealed class ReembolsoAppService(
    IAppDbContext dbContext,
    ILookupCacheService lookupCache,
    IClock clock,
    IReembolsoRecorrenteService recorrente) : IReembolsoAppService
{
    public async Task<CriarReembolsoContaPagarResponse> CriarReembolsoContaPagarAsync(
        CriarReembolsoContaPagarRequest request,
        CancellationToken cancellationToken)
    {
        // ── Validar request ──────────────────────────────────────────────────
        if (request.PagadoresIds is null || request.PagadoresIds.Count == 0)
            throw ValidationExceptionFactory.Create("PagadoresIds", "Informe ao menos um pagador para o reembolso.");

        if (request.ValorTotal <= 0)
            throw ValidationExceptionFactory.Create("ValorTotal", "Valor do reembolso deve ser maior que zero.");

        var formaPagamento = await lookupCache.GetFormaPagamentoByIdAsync(request.FormaPagamentoId, cancellationToken)
            ?? throw ValidationExceptionFactory.Create("FormaPagamentoId", "Forma de pagamento não encontrada.");

        // Validar pagadores
        var pagadorIds = request.PagadoresIds.Distinct().ToArray();
        var pagadoresExistentes = await dbContext.Pessoas
            .Where(x => pagadorIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Nome, x.Ativo })
            .ToArrayAsync(cancellationToken);

        if (pagadoresExistentes.Length != pagadorIds.Length)
            throw ValidationExceptionFactory.Create("PagadoresIds", "Um ou mais responsáveis não foram encontrados.");

        var pagadorInativo = pagadoresExistentes.FirstOrDefault(x => !x.Ativo);
        if (pagadorInativo is not null)
            throw ValidationExceptionFactory.Create("PagadoresIds",
                $"A pessoa '{pagadorInativo.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");

        var nomePorPagador = pagadoresExistentes.ToDictionary(x => x.Id, x => x.Nome);

        // ── Carregar conta de origem e grupo de parcelas ─────────────────────
        var contaOrigem = await dbContext.ContasPagar
            .SingleOrDefaultAsync(x => x.Id == request.ContaOrigemId, cancellationToken)
            ?? throw ValidationExceptionFactory.Create("ContaOrigemId", "Conta a pagar de origem não encontrada.");

        // Reembolso anterior: só bloqueia se ainda tiver conta a receber ativa; com todas canceladas, a origem
        // é liberada aqui mesmo (PRD-02). Para desfazer um ativo há POST /reembolsos/{grupo}/cancelar.
        if (contaOrigem.GrupoReembolsoId is { } grupoAnterior)
        {
            if (await ExisteContaAtivaNoGrupoAsync(grupoAnterior, cancellationToken))
                throw ValidationExceptionFactory.Create("ContaOrigemId", "Esta conta já possui um reembolso ativo. Cancele o reembolso existente antes de criar um novo.");

            await LiberarContasPagarDoGrupoAsync(grupoAnterior, cancellationToken);
        }

        IReadOnlyList<ContaPagar> parcelasOrigem;
        if (request.ParcelarIgual && contaOrigem.GrupoParcelamentoId.HasValue)
        {
            // A partir da parcela escolhida e sem as canceladas (PRD-02): reembolsar a parcela 5/10 não espalha o
            // valor pelas parcelas 1 a 4. Parcelas já pagas continuam: reembolsar despesa paga é o caso comum.
            parcelasOrigem = await dbContext.ContasPagar
                .Where(x => x.GrupoParcelamentoId == contaOrigem.GrupoParcelamentoId &&
                            x.NumeroParcela >= contaOrigem.NumeroParcela &&
                            x.StatusContaId != StatusConta.CanceladaId)
                .OrderBy(x => x.NumeroParcela)
                .ToListAsync(cancellationToken);

            if (parcelasOrigem.Any(x => x.GrupoReembolsoId.HasValue && x.Id != contaOrigem.Id))
                throw ValidationExceptionFactory.Create("ContaOrigemId", "Uma das parcelas seguintes já possui reembolso ativo; cancele-o antes de reembolsar a série.");
        }
        else
        {
            parcelasOrigem = [contaOrigem];
        }

        var quantidadeParcelas = request.ParcelarIgual ? parcelasOrigem.Count : 1;

        // Ocorrência de despesa recorrente: por padrão o reembolso acompanha a recorrência (cada ocorrência,
        // já gerada ou futura, ganha o seu). AplicarNaRecorrencia=false reembolsa só esta ocorrência.
        RegraRecorrencia? regraRecorrente = null;
        if (quantidadeParcelas == 1 && contaOrigem.RegraRecorrenciaId is { } regraOrigemId &&
            request.AplicarNaRecorrencia != false)
        {
            regraRecorrente = await dbContext.RegrasRecorrencia
                .SingleOrDefaultAsync(x => x.Id == regraOrigemId, cancellationToken);
            if (regraRecorrente is { GrupoReembolsoRecorrenteId: { } grupoExistente } &&
                await ExisteContaAtivaNoGrupoAsync(grupoExistente, cancellationToken))
                throw ValidationExceptionFactory.Create("ContaOrigemId",
                    "A recorrência desta despesa já tem reembolso recorrente. Edite-o ou cancele-o antes de criar outro.");
            if (regraRecorrente?.TipoLancamento != TipoLancamentoRecorrencia.ContaPagar) regraRecorrente = null;
        }

        // Recebedor (membro que recebe): o informado ou, por padrão, o pagador/responsável da origem.
        var (recebedorId, recebedorNome) = await ResolverResponsavelAsync(
            request.RecebedorId, contaOrigem.PagadorId, "RecebedorId", cancellationToken);
        // Quem reembolsa não recebe o próprio reembolso.
        if (request.RecebedorId is { } recebedorEscolhido && pagadorIds.Contains(recebedorEscolhido))
            throw ValidationExceptionFactory.Create("RecebedorId",
                $"'{recebedorNome}' não pode ser pagador e recebedor do mesmo reembolso. Escolha outra pessoa como recebedor.");
        var hoje = DataReferencia.Hoje(clock);

        // Compra no cartão: cada parcela do reembolso vence junto com a fatura da sua parcela de origem
        // (a data da conta a pagar é a da parcela no cartão, não a do pagamento da fatura).
        var cartaoOrigem = request.ParcelarIgual && contaOrigem.CartaoId is { } cartaoOrigemId
            ? await dbContext.Cartoes.AsNoTracking()
                .Where(x => x.Id == cartaoOrigemId)
                .Select(x => new { x.DiaFechamentoFatura, x.DiaVencimentoFatura })
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        DateOnly VencimentoDaParcela(ContaPagar parcela) => cartaoOrigem is null
            ? parcela.DataVencimento
            : FaturaCartaoCompetencia.CalcularPorDataVencimento(
                parcela.DataVencimento, cartaoOrigem.DiaFechamentoFatura, cartaoOrigem.DiaVencimentoFatura).DataVencimento;

        // Validar rateios
        var rateioIds = request.Rateios.Select(r => r.ContaGerencialId).Distinct().ToArray();
        await ContaGerencialLancamentoValidator.ValidarContasLancaveisPorTipoAsync(
            dbContext,
            rateioIds,
            ControleFinanceiro.Domain.Cadastros.ContasGerenciais.TipoContaGerencial.Receita,
            "Rateios",
            "Uma ou mais contas gerenciais não foram encontradas.",
            "Somente contas gerenciais filhas podem ser usadas em rateios.",
            "Contas a receber aceitam apenas contas gerenciais de receita.",
            cancellationToken);

        // ── Distribuir valor por pagador ──────────────────────────────────────
        var valorTotalPorPagador = DistribuirValorPorPagador(request.ValorTotal, pagadorIds.Length);
        var grupoReembolsoId = Guid.NewGuid();
        var todasContasReceber = new List<ContaReceber>();

        for (var iPagador = 0; iPagador < pagadorIds.Length; iPagador++)
        {
            var pagadorId = pagadorIds[iPagador];
            var valorPagador = valorTotalPorPagador[iPagador];
            var grupoResponsaveisId = Guid.NewGuid(); // um grupo por pagador

            // Distribuir valor do pagador pelas parcelas
            var valoresParcelas = DistribuirValorPorPagador(valorPagador, quantidadeParcelas);
            var rateios = ConverterRateios(request.Rateios);

            for (var iParcela = 0; iParcela < quantidadeParcelas; iParcela++)
            {
                var pagarParcela = parcelasOrigem[iParcela];
                var valorParcela = valoresParcelas[iParcela];
                var dataVenc = request.ParcelarIgual ? VencimentoDaParcela(pagarParcela) : request.DataVencimento;
                var rateiosParcela = ParcelamentoHelper.DistribuirRateios(rateios, valorParcela, request.ValorTotal);

                var descricaoParcela = quantidadeParcelas > 1
                    ? ContaReceber.AjustarDescricaoParcela(request.Descricao, iParcela + 1, quantidadeParcelas)
                    : request.Descricao;

                var conta = ContaReceber.Criar(
                    null,
                    hoje,
                    recebedorId,
                    pagadorId,
                    dataVenc,
                    request.FormaPagamentoId,
                    null,
                    null,
                    valorParcela,
                    0m, 0m, 0m,
                    quantidadeParcelas,
                    iParcela + 1,
                    quantidadeParcelas > 1 ? grupoResponsaveisId : (Guid?)null,
                    descricaoParcela,
                    request.Observacao,
                    StatusInicialParcela(quantidadeParcelas, dataVenc, hoje),
                    false,
                    null,
                    OrigemLancamento.Manual,
                    rateiosParcela);

                conta.DefinirGrupoReembolso(grupoReembolsoId);
                conta.DefinirGrupoRecebedores(grupoResponsaveisId);
                conta.VincularContaContraria(pagarParcela.Id, Domain.Financeiro.TipoContaVinculada.Pagar);

                todasContasReceber.Add(conta);
            }
        }

        // ── Persistir ────────────────────────────────────────────────────────
        dbContext.ContasReceber.AddRange(todasContasReceber);
        dbContext.RateiosContaGerencial.AddRange(todasContasReceber.SelectMany(x => x.Rateios));

        // Marcar todas as contas_pagar do grupo com GrupoReembolsoId
        foreach (var pagar in parcelasOrigem)
            pagar.DefinirGrupoReembolso(grupoReembolsoId);

        if (regraRecorrente is not null)
        {
            var competenciaOrigem = ModeloReembolsoRecorrente.CompetenciaDaOcorrencia(contaOrigem);
            var modelo = new ModeloReembolsoRecorrente(
                grupoReembolsoId, pagadorIds, recebedorId, request.FormaPagamentoId, request.ValorTotal,
                request.DataVencimento.Day,
                ModeloReembolsoRecorrente.MesesEntre(competenciaOrigem, ModeloReembolsoRecorrente.Competencia(request.DataVencimento)),
                competenciaOrigem, request.Descricao, request.Observacao,
                request.Rateios.Select(r => new RateioModeloReembolso(r.ContaGerencialId, r.Valor)).ToArray());
            regraRecorrente.DefinirReembolsoRecorrente(grupoReembolsoId, modelo.Serializar());
            todasContasReceber.AddRange(await recorrente.GerarAsync(regraRecorrente, cancellationToken));
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        // ── Construir response ────────────────────────────────────────────────
        var nomesFaltando = todasContasReceber.Select(x => x.PagadorId).Where(id => !nomePorPagador.ContainsKey(id)).ToArray();
        foreach (var p in await dbContext.Pessoas.Where(x => nomesFaltando.Contains(x.Id)).Select(x => new { x.Id, x.Nome }).ToArrayAsync(cancellationToken))
            nomePorPagador[p.Id] = p.Nome;
        var resumos = todasContasReceber.OrderBy(x => x.DataVencimento).Select(cr => new ReembolsoContaResumo(
            cr.Id,
            cr.PagadorId,
            nomePorPagador[cr.PagadorId],
            cr.NumeroParcela,
            cr.QuantidadeParcelas,
            cr.ValorLiquido,
            cr.DataVencimento,
            cr.Descricao,
            cr.RecebedorId,
            recebedorNome,
            cr.StatusContaId)).ToList();

        return new CriarReembolsoContaPagarResponse(grupoReembolsoId, resumos, regraRecorrente is not null, regraRecorrente?.Id);
    }

    public async Task<CriarReembolsoContaReceberResponse> CriarReembolsoContaReceberAsync(
        CriarReembolsoContaReceberRequest request,
        CancellationToken cancellationToken)
    {
        // Espelho de CriarReembolsoContaPagarAsync: mesma validação e mesmos bloqueios,
        // trocando o lado gerado (contas a pagar para os recebedores responsáveis).
        if (request.RecebedoresIds is null || request.RecebedoresIds.Count == 0)
            throw ValidationExceptionFactory.Create("RecebedoresIds", "Informe ao menos um recebedor para o reembolso.");

        if (request.ValorTotal <= 0)
            throw ValidationExceptionFactory.Create("ValorTotal", "Valor do reembolso deve ser maior que zero.");

        var formaPagamento = await lookupCache.GetFormaPagamentoByIdAsync(request.FormaPagamentoId, cancellationToken)
            ?? throw ValidationExceptionFactory.Create("FormaPagamentoId", "Forma de pagamento não encontrada.");

        var recebedorIds = request.RecebedoresIds.Distinct().ToArray();
        var recebedoresExistentes = await dbContext.Pessoas
            .Where(x => recebedorIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Nome })
            .ToArrayAsync(cancellationToken);

        if (recebedoresExistentes.Length != recebedorIds.Length)
            throw ValidationExceptionFactory.Create("RecebedoresIds", "Um ou mais responsáveis não foram encontrados.");

        var nomePorRecebedor = recebedoresExistentes.ToDictionary(x => x.Id, x => x.Nome);

        var contaOrigem = await dbContext.ContasReceber
            .SingleOrDefaultAsync(x => x.Id == request.ContaOrigemId, cancellationToken)
            ?? throw ValidationExceptionFactory.Create("ContaOrigemId", "Conta a receber de origem não encontrada.");

        // Reembolso anterior: só bloqueia se ainda tiver conta a pagar ativa; com todas canceladas, a
        // origem é liberada aqui mesmo (PRD-02). Para desfazer um ativo há POST /reembolsos/{grupo}/cancelar.
        if (contaOrigem.GrupoReembolsoId is { } grupoAnterior)
        {
            if (await ExisteContaPagarAtivaNoGrupoAsync(grupoAnterior, cancellationToken))
                throw ValidationExceptionFactory.Create("ContaOrigemId", "Esta conta já possui um reembolso ativo. Cancele o reembolso existente antes de criar um novo.");

            await LiberarContasReceberDoGrupoAsync(grupoAnterior, cancellationToken);
        }

        IReadOnlyList<ContaReceber> parcelasOrigem;
        if (request.ParcelarIgual && contaOrigem.GrupoParcelamentoId.HasValue)
        {
            // A partir da parcela escolhida e sem as canceladas (PRD-02), como no sentido conta a pagar.
            // Parcelas já recebidas continuam: repassar receita recebida é o caso comum.
            parcelasOrigem = await dbContext.ContasReceber
                .Where(x => x.GrupoParcelamentoId == contaOrigem.GrupoParcelamentoId &&
                            x.NumeroParcela >= contaOrigem.NumeroParcela &&
                            x.StatusContaId != StatusConta.CanceladaId)
                .OrderBy(x => x.NumeroParcela)
                .ToListAsync(cancellationToken);

            if (parcelasOrigem.Any(x => x.GrupoReembolsoId.HasValue && x.Id != contaOrigem.Id))
                throw ValidationExceptionFactory.Create("ContaOrigemId", "Uma das parcelas seguintes já possui reembolso ativo; cancele-o antes de reembolsar a série.");
        }
        else
        {
            parcelasOrigem = [contaOrigem];
        }

        var quantidadeParcelas = request.ParcelarIgual ? parcelasOrigem.Count : 1;

        // Pagador do repasse (membro que paga): o informado ou, por padrão, o recebedor/responsável da origem.
        var (pagadorRepasseId, pagadorRepasseNome) = await ResolverResponsavelAsync(
            request.PagadorId, contaOrigem.RecebedorId, "PagadorId", cancellationToken);
        var hoje = DataReferencia.Hoje(clock);

        var rateioIds = request.Rateios.Select(r => r.ContaGerencialId).Distinct().ToArray();
        await ContaGerencialLancamentoValidator.ValidarContasLancaveisPorTipoAsync(
            dbContext,
            rateioIds,
            ControleFinanceiro.Domain.Cadastros.ContasGerenciais.TipoContaGerencial.Despesa,
            "Rateios",
            "Uma ou mais contas gerenciais não foram encontradas.",
            "Somente contas gerenciais filhas podem ser usadas em rateios.",
            "Contas a pagar aceitam apenas contas gerenciais de despesa.",
            cancellationToken);

        var valorTotalPorRecebedor = DistribuirValorPorPagador(request.ValorTotal, recebedorIds.Length);
        var grupoReembolsoId = Guid.NewGuid();
        var todasContasPagar = new List<ContaPagar>();

        for (var iRecebedor = 0; iRecebedor < recebedorIds.Length; iRecebedor++)
        {
            var recebedorId = recebedorIds[iRecebedor];
            var valorRecebedor = valorTotalPorRecebedor[iRecebedor];
            var grupoResponsaveisId = Guid.NewGuid(); // um grupo por recebedor

            var valoresParcelas = DistribuirValorPorPagador(valorRecebedor, quantidadeParcelas);
            var rateios = ConverterRateios(request.Rateios);

            for (var iParcela = 0; iParcela < quantidadeParcelas; iParcela++)
            {
                var receberParcela = parcelasOrigem[iParcela];
                var valorParcela = valoresParcelas[iParcela];
                var dataVenc = request.ParcelarIgual ? receberParcela.DataVencimento : request.DataVencimento;
                var rateiosParcela = ParcelamentoHelper.DistribuirRateios(rateios, valorParcela, request.ValorTotal);

                var descricaoParcela = quantidadeParcelas > 1
                    ? ContaReceber.AjustarDescricaoParcela(request.Descricao, iParcela + 1, quantidadeParcelas)
                    : request.Descricao;

                var conta = ContaPagar.Criar(
                    null,
                    hoje,
                    pagadorRepasseId,
                    recebedorId,
                    dataVenc,
                    request.FormaPagamentoId,
                    null,
                    null,
                    valorParcela,
                    0m, 0m, 0m,
                    quantidadeParcelas,
                    iParcela + 1,
                    quantidadeParcelas > 1 ? grupoResponsaveisId : (Guid?)null,
                    null,
                    descricaoParcela,
                    request.Observacao,
                    StatusInicialParcela(quantidadeParcelas, dataVenc, hoje),
                    false,
                    null,
                    OrigemLancamento.Manual,
                    rateiosParcela);

                conta.DefinirGrupoReembolso(grupoReembolsoId);
                conta.DefinirGrupoPagadores(grupoResponsaveisId);
                conta.VincularContaContraria(receberParcela.Id, Domain.Financeiro.TipoContaVinculada.Receber);

                todasContasPagar.Add(conta);
            }
        }

        dbContext.ContasPagar.AddRange(todasContasPagar);
        dbContext.RateiosContaGerencial.AddRange(todasContasPagar.SelectMany(x => x.Rateios));

        foreach (var receber in parcelasOrigem)
            receber.DefinirGrupoReembolso(grupoReembolsoId);

        await dbContext.SaveChangesAsync(cancellationToken);

        var resumos = todasContasPagar.Select(cp => new ReembolsoContaPagarResumo(
            cp.Id,
            cp.RecebedorId,
            nomePorRecebedor[cp.RecebedorId],
            cp.NumeroParcela,
            cp.QuantidadeParcelas,
            cp.ValorLiquido,
            cp.DataVencimento,
            cp.Descricao,
            cp.PagadorId,
            pagadorRepasseNome,
            cp.StatusContaId)).ToList();

        return new CriarReembolsoContaReceberResponse(grupoReembolsoId, resumos);
    }

    /// <summary>Reembolso recorrente para a tela de recorrências: modelo, despesa de origem e ocorrências geradas.</summary>
    public async Task<Guid?> ResolverGrupoPorLancamentoAsync(Guid lancamentoId, CancellationToken cancellationToken) =>
        await dbContext.ContasReceber.AsNoTracking().Where(x => x.Id == lancamentoId).Select(x => x.GrupoReembolsoId).FirstOrDefaultAsync(cancellationToken)
        ?? await dbContext.ContasPagar.AsNoTracking().Where(x => x.Id == lancamentoId).Select(x => x.GrupoReembolsoId).FirstOrDefaultAsync(cancellationToken);

    public async Task<ReembolsoRecorrenteDetalheResponse?> ObterRecorrenteAsync(
        Guid grupoReembolsoId, CancellationToken cancellationToken)
    {
        var itens = await ReembolsoRecorrenteVisao.ListarAsync(dbContext, cancellationToken, grupoReembolsoId);
        return itens.Count == 0 ? null : ReembolsoRecorrenteVisao.ParaDetalhe(itens[0]);
    }

    public async Task<CancelarReembolsoResponse?> CancelarReembolsoAsync(Guid grupoReembolsoId, CancellationToken cancellationToken)
    {
        var contasReceber = await dbContext.ContasReceber
            .Where(x => x.GrupoReembolsoId == grupoReembolsoId)
            .ToListAsync(cancellationToken);
        var contasPagar = await dbContext.ContasPagar
            .Where(x => x.GrupoReembolsoId == grupoReembolsoId)
            .ToListAsync(cancellationToken);

        if (contasReceber.Count == 0 && contasPagar.Count == 0)
            return null;

        // Geradas são as que apontam para a parcela de origem (ContaVinculadaId); a origem só carrega
        // o grupo. Vale nos dois sentidos: pagar→receber e receber→pagar.
        var receberGeradas = contasReceber.Where(x => x.ContaVinculadaId.HasValue).ToList();
        var pagarGeradas = contasPagar.Where(x => x.ContaVinculadaId.HasValue).ToList();
        var receberOrigem = contasReceber.Where(x => !x.ContaVinculadaId.HasValue).ToList();
        var pagarOrigem = contasPagar.Where(x => !x.ContaVinculadaId.HasValue).ToList();

        // Reembolso recorrente: cancela as contas em aberto e mantém as liquidadas (e o vínculo da ocorrência
        // delas); o modelo sai da regra, então as ocorrências novas da despesa não ganham mais reembolso.
        var regra = await dbContext.RegrasRecorrencia
            .SingleOrDefaultAsync(x => x.GrupoReembolsoRecorrenteId == grupoReembolsoId, cancellationToken);
        if (regra is not null)
        {
            var mantidas = receberGeradas
                .Where(x => x.StatusContaId == StatusConta.LiquidadaId || x.StatusContaId == StatusConta.ParcialId)
                .ToList();
            var canceladasRecorrente = 0;
            foreach (var conta in receberGeradas.Except(mantidas).Where(x => x.StatusContaId != StatusConta.CanceladaId))
            {
                conta.Cancelar();
                canceladasRecorrente++;
            }
            var origensMantidas = mantidas.Select(x => x.ContaVinculadaId!.Value).ToHashSet();
            var liberadas = 0;
            foreach (var conta in pagarOrigem.Where(x => !origensMantidas.Contains(x.Id)))
            {
                conta.LimparGrupoReembolso();
                liberadas++;
            }
            regra.RemoverReembolsoRecorrente();
            await dbContext.SaveChangesAsync(cancellationToken);
            return new CancelarReembolsoResponse(
                grupoReembolsoId, canceladasRecorrente, liberadas, 0, 0, mantidas.Count, true);
        }

        if (receberGeradas.Any(x => x.StatusContaId == StatusConta.LiquidadaId || x.StatusContaId == StatusConta.ParcialId) ||
            pagarGeradas.Any(x => x.StatusContaId == StatusConta.LiquidadaId || x.StatusContaId == StatusConta.ParcialId))
            throw ValidationExceptionFactory.Create("GrupoReembolsoId",
                "O reembolso já tem liquidação registrada. Estorne as liquidações antes de cancelá-lo.");

        var receberCanceladas = 0;
        foreach (var conta in receberGeradas.Where(x => x.StatusContaId != StatusConta.CanceladaId))
        {
            conta.Cancelar();
            receberCanceladas++;
        }

        var pagarCanceladas = 0;
        foreach (var conta in pagarGeradas.Where(x => x.StatusContaId != StatusConta.CanceladaId))
        {
            conta.Cancelar();
            pagarCanceladas++;
        }

        foreach (var conta in pagarOrigem)
            conta.LimparGrupoReembolso();
        foreach (var conta in receberOrigem)
            conta.LimparGrupoReembolso();

        await dbContext.SaveChangesAsync(cancellationToken);
        return new CancelarReembolsoResponse(
            grupoReembolsoId, receberCanceladas, pagarOrigem.Count, pagarCanceladas, receberOrigem.Count);
    }

    private Task<bool> ExisteContaAtivaNoGrupoAsync(Guid grupoReembolsoId, CancellationToken cancellationToken) =>
        dbContext.ContasReceber.AnyAsync(
            x => x.GrupoReembolsoId == grupoReembolsoId && x.ContaVinculadaId != null &&
                 x.StatusContaId != StatusConta.CanceladaId,
            cancellationToken);

    private Task<bool> ExisteContaPagarAtivaNoGrupoAsync(Guid grupoReembolsoId, CancellationToken cancellationToken) =>
        dbContext.ContasPagar.AnyAsync(
            x => x.GrupoReembolsoId == grupoReembolsoId && x.ContaVinculadaId != null &&
                 x.StatusContaId != StatusConta.CanceladaId,
            cancellationToken);

    private async Task LiberarContasPagarDoGrupoAsync(Guid grupoReembolsoId, CancellationToken cancellationToken)
    {
        var contas = await dbContext.ContasPagar
            .Where(x => x.GrupoReembolsoId == grupoReembolsoId && x.ContaVinculadaId == null)
            .ToListAsync(cancellationToken);
        foreach (var conta in contas)
            conta.LimparGrupoReembolso();
    }

    private async Task LiberarContasReceberDoGrupoAsync(Guid grupoReembolsoId, CancellationToken cancellationToken)
    {
        var contas = await dbContext.ContasReceber
            .Where(x => x.GrupoReembolsoId == grupoReembolsoId && x.ContaVinculadaId == null)
            .ToListAsync(cancellationToken);
        foreach (var conta in contas)
            conta.LimparGrupoReembolso();
    }

    // ── Reembolso recorrente: backfill e edição com propagação ────────────────

    public async Task<CriarReembolsoContaPagarResponse?> AplicarNaRecorrenciaAsync(
        Guid grupoReembolsoId, CancellationToken cancellationToken)
    {
        var geradas = await dbContext.ContasReceber
            .Where(x => x.GrupoReembolsoId == grupoReembolsoId && x.ContaVinculadaId != null &&
                        x.TipoContaVinculada == Domain.Financeiro.TipoContaVinculada.Pagar)
            .OrderBy(x => x.DataVencimento)
            .ToListAsync(cancellationToken);
        if (geradas.Count == 0) return null;

        var ativas = geradas.Where(x => x.StatusContaId != StatusConta.CanceladaId).ToList();
        if (ativas.Count == 0)
            throw ValidationExceptionFactory.Create("GrupoReembolsoId", "O reembolso está cancelado; crie um novo reembolso.");

        var origemId = ativas[0].ContaVinculadaId!.Value;
        if (ativas.Any(x => x.ContaVinculadaId != origemId) &&
            !await dbContext.RegrasRecorrencia.AnyAsync(x => x.GrupoReembolsoRecorrenteId == grupoReembolsoId, cancellationToken))
            throw ValidationExceptionFactory.Create("GrupoReembolsoId",
                "Reembolso parcelado não pode ser aplicado à recorrência.");

        var origem = await dbContext.ContasPagar.SingleOrDefaultAsync(x => x.Id == origemId, cancellationToken)
            ?? throw ValidationExceptionFactory.Create("GrupoReembolsoId", "Conta de origem do reembolso não encontrada.");
        if (origem.RegraRecorrenciaId is not { } regraId)
            throw ValidationExceptionFactory.Create("GrupoReembolsoId", "A despesa de origem não é recorrente.");
        var regra = await dbContext.RegrasRecorrencia.SingleAsync(x => x.Id == regraId, cancellationToken);

        if (regra.GrupoReembolsoRecorrenteId is { } grupoAtual && grupoAtual != grupoReembolsoId &&
            await ExisteContaAtivaNoGrupoAsync(grupoAtual, cancellationToken))
            throw ValidationExceptionFactory.Create("GrupoReembolsoId",
                "A recorrência desta despesa já tem outro reembolso recorrente. Cancele-o antes.");

        if (regra.GrupoReembolsoRecorrenteId != grupoReembolsoId)
        {
            // Modelo tirado do reembolso existente (o primeiro): pagadores, recebedor, forma, valor, rateio,
            // descrição e padrão de vencimento relativo à ocorrência.
            var daOrigem = ativas.Where(x => x.ContaVinculadaId == origemId).ToList();
            var ids = daOrigem.Select(x => x.Id).ToArray();
            var rateios = await dbContext.RateiosContaGerencial.AsNoTracking()
                .Where(x => x.ContaReceberId != null && ids.Contains(x.ContaReceberId.Value))
                .ToListAsync(cancellationToken);
            var primeira = daOrigem[0];
            var competenciaOrigem = ModeloReembolsoRecorrente.CompetenciaDaOcorrencia(origem);
            var modelo = new ModeloReembolsoRecorrente(
                grupoReembolsoId,
                daOrigem.Select(x => x.PagadorId).Distinct().ToArray(),
                primeira.RecebedorId,
                primeira.FormaPagamentoId,
                daOrigem.Sum(x => x.ValorLiquido),
                primeira.DataVencimento.Day,
                ModeloReembolsoRecorrente.MesesEntre(competenciaOrigem, ModeloReembolsoRecorrente.Competencia(primeira.DataVencimento)),
                competenciaOrigem,
                primeira.Descricao,
                primeira.Observacao,
                rateios.GroupBy(x => x.ContaGerencialId)
                    .Select(g => new RateioModeloReembolso(g.Key, g.Sum(x => x.Valor))).ToArray());
            regra.DefinirReembolsoRecorrente(grupoReembolsoId, modelo.Serializar());
            origem.DefinirGrupoReembolso(grupoReembolsoId);
        }

        var criadas = await recorrente.GerarAsync(regra, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        var pessoaIds = criadas.Select(x => x.PagadorId)
            .Concat(criadas.Where(x => x.RecebedorId.HasValue).Select(x => x.RecebedorId!.Value)).Distinct().ToArray();
        var nomes = await dbContext.Pessoas.Where(x => pessoaIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Nome, cancellationToken);
        return new CriarReembolsoContaPagarResponse(
            grupoReembolsoId,
            criadas.OrderBy(x => x.DataVencimento).Select(cr => new ReembolsoContaResumo(
                cr.Id, cr.PagadorId, nomes.GetValueOrDefault(cr.PagadorId, ""), 1, 1, cr.ValorLiquido,
                cr.DataVencimento, cr.Descricao, cr.RecebedorId,
                cr.RecebedorId is { } r ? nomes.GetValueOrDefault(r) : null, cr.StatusContaId)).ToList(),
            true,
            regra.Id);
    }

    public Task<PropagacaoReembolsoResponse> PreverPropagacaoAsync(
        Guid grupoReembolsoId, PropagarReembolsoRecorrenteRequest request, CancellationToken cancellationToken) =>
        ProcessarPropagacaoAsync(grupoReembolsoId, request, aplicar: false, cancellationToken);

    public Task<PropagacaoReembolsoResponse> PropagarAsync(
        Guid grupoReembolsoId, PropagarReembolsoRecorrenteRequest request, CancellationToken cancellationToken) =>
        ProcessarPropagacaoAsync(grupoReembolsoId, request, aplicar: true, cancellationToken);

    internal const string EscopoSoEsta = "SoEsta";
    internal const string EscopoEstaEFuturas = "EstaEFuturas";

    /// <summary>
    /// Edição de reembolso recorrente. Regras: liquidadas (e parciais/canceladas) nunca mudam; contas futuras
    /// editadas individualmente SÃO sobrescritas (a prévia as marca como "editada individualmente, será
    /// sobrescrita"); o valor do reembolso é independente do valor da despesa; o dia novo vale com o limite do
    /// último dia nos meses curtos e o mês de cada conta é mantido. Com "EstaEFuturas" o modelo da regra também
    /// muda, e as ocorrências geradas depois já nascem com os valores novos.
    /// </summary>
    private async Task<PropagacaoReembolsoResponse> ProcessarPropagacaoAsync(
        Guid grupoReembolsoId, PropagarReembolsoRecorrenteRequest request, bool aplicar, CancellationToken cancellationToken)
    {
        var escopo = string.Equals(request.Escopo, EscopoSoEsta, StringComparison.OrdinalIgnoreCase) ? EscopoSoEsta
            : string.Equals(request.Escopo, EscopoEstaEFuturas, StringComparison.OrdinalIgnoreCase) ? EscopoEstaEFuturas
            : throw ValidationExceptionFactory.Create("Escopo", "Escopo deve ser 'SoEsta' ou 'EstaEFuturas'.");

        var regra = await dbContext.RegrasRecorrencia
            .SingleOrDefaultAsync(x => x.GrupoReembolsoRecorrenteId == grupoReembolsoId, cancellationToken)
            ?? throw ValidationExceptionFactory.Create("GrupoReembolsoId", "Reembolso recorrente não encontrado.");
        var modelo = ModeloReembolsoRecorrente.Ler(regra.ReembolsoRecorrenteJson)!;

        if (request.Valor is <= 0)
            throw ValidationExceptionFactory.Create("Valor", "Valor do reembolso deve ser maior que zero.");
        if (request.DiaVencimento is < 1 or > 31)
            throw ValidationExceptionFactory.Create("DiaVencimento", "Dia de vencimento deve estar entre 1 e 31.");
        if (request.PagadorId.HasValue && modelo.PagadoresIds.Count > 1)
            throw ValidationExceptionFactory.Create("PagadorId",
                "Reembolso com mais de um pagador: troque o pagador conta a conta.");
        if (request.PagadorId is { } pagadorNovo)
            await ReembolsoRecorrenteService.ValidarPessoasAsync(dbContext, [pagadorNovo], "PagadorId", cancellationToken);
        if (request.RecebedorId is { } recebedorNovo)
            await ReembolsoRecorrenteService.ValidarPessoasAsync(dbContext, [recebedorNovo], "RecebedorId", cancellationToken);
        if (request.FormaPagamentoId is { } formaNova &&
            await lookupCache.GetFormaPagamentoByIdAsync(formaNova, cancellationToken) is null)
            throw ValidationExceptionFactory.Create("FormaPagamentoId", "Forma de pagamento não encontrada.");
        if (request.ContaGerencialId is { } cgNova)
            await ContaGerencialLancamentoValidator.ValidarContasLancaveisPorTipoAsync(
                dbContext, [cgNova], TipoContaGerencial.Receita, "ContaGerencialId",
                "Conta gerencial não encontrada.", "Somente contas gerenciais filhas podem ser usadas em rateios.",
                "Contas a receber aceitam apenas contas gerenciais de receita.", cancellationToken);

        var contas = await dbContext.ContasReceber
            .Where(x => x.GrupoReembolsoId == grupoReembolsoId && x.ContaVinculadaId != null)
            .OrderBy(x => x.DataVencimento)
            .ToListAsync(cancellationToken);
        var referencia = contas.SingleOrDefault(x => x.Id == request.ContaReceberId)
            ?? throw ValidationExceptionFactory.Create("ContaReceberId", "A conta informada não pertence a este reembolso.");
        if (ReembolsoRecorrenteService.StatusQueNaoMudam.Contains(referencia.StatusContaId))
            throw ValidationExceptionFactory.Create("ContaReceberId",
                "Esta conta do reembolso já foi liquidada ou cancelada e não pode ser alterada.");

        var alvo = escopo == EscopoSoEsta
            ? [referencia]
            : contas.Where(x => x.DataVencimento >= referencia.DataVencimento && x.StatusContaId != StatusConta.CanceladaId).ToList();
        var liquidadas = alvo.Count(x => x.StatusContaId is var s && (s == StatusConta.LiquidadaId || s == StatusConta.ParcialId));
        alvo = alvo.Where(x => !ReembolsoRecorrenteService.StatusQueNaoMudam.Contains(x.StatusContaId)).ToList();

        var statusCodigos = await dbContext.StatusContas.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Codigo, cancellationToken);
        var valorEsperado = ParcelamentoHelper.Distribuir(modelo.ValorTotal, modelo.PagadoresIds.Count).First();
        var itens = new List<ItemPropagacaoReembolso>();
        var planos = new List<(ContaReceber Conta, DateOnly Vencimento, decimal Valor)>();
        foreach (var conta in alvo)
        {
            var mes = ModeloReembolsoRecorrente.Competencia(conta.DataVencimento);
            var vencNovo = request.DiaVencimento is { } dia ? ModeloReembolsoRecorrente.VencimentoPara(dia, mes) : conta.DataVencimento;
            var valorNovo = request.Valor ?? conta.ValorLiquido;
            var editada = conta.Id != referencia.Id && (
                conta.ValorLiquido != valorEsperado ||
                !modelo.PagadoresIds.Contains(conta.PagadorId) ||
                conta.RecebedorId != modelo.RecebedorId ||
                conta.FormaPagamentoId != modelo.FormaPagamentoId ||
                conta.DataVencimento != ModeloReembolsoRecorrente.VencimentoPara(modelo.DiaVencimento, mes));
            itens.Add(new ItemPropagacaoReembolso(
                conta.Id, $"{mes.Year:D4}-{mes.Month:D2}", conta.DataVencimento, vencNovo, conta.ValorLiquido, valorNovo,
                statusCodigos.GetValueOrDefault(conta.StatusContaId, ""), editada));
            planos.Add((conta, vencNovo, valorNovo));
        }

        if (aplicar)
        {
            foreach (var (conta, vencimento, valor) in planos)
            {
                var rateiosAtuais = await dbContext.RateiosContaGerencial
                    .Where(x => x.ContaReceberId == conta.Id).ToListAsync(cancellationToken);
                IReadOnlyCollection<RateioPlano> rateios = request.ContaGerencialId is { } cg
                    ? [RateioPlano.Create(cg, valor)]
                    : ParcelamentoHelper.DistribuirRateios(
                        rateiosAtuais.Select(x => RateioPlano.Create(x.ContaGerencialId, x.Valor)).ToArray(),
                        valor, rateiosAtuais.Sum(x => x.Valor));
                var valorOriginal = decimal.Round(valor + conta.ValorDesconto - conta.ValorJuros - conta.ValorMulta, 2, MidpointRounding.AwayFromZero);
                conta.Atualizar(
                    conta.NumeroDocumento, conta.DataEmissao, request.RecebedorId ?? conta.RecebedorId,
                    request.PagadorId ?? conta.PagadorId, vencimento, request.FormaPagamentoId ?? conta.FormaPagamentoId,
                    conta.CartaoId, conta.ContaBancariaId, valorOriginal, conta.ValorDesconto, conta.ValorJuros,
                    conta.ValorMulta, conta.Descricao, conta.Observacao, rateios);
                dbContext.RateiosContaGerencial.RemoveRange(rateiosAtuais);
                dbContext.RateiosContaGerencial.AddRange(conta.Rateios);
            }

            if (escopo == EscopoEstaEFuturas)
            {
                var valorTotal = request.Valor is { } v ? v * modelo.PagadoresIds.Count : modelo.ValorTotal;
                var rateiosModelo = request.ContaGerencialId is { } cgModelo
                    ? [new RateioModeloReembolso(cgModelo, valorTotal)]
                    : ReembolsoRecorrenteService.RateiosPara(modelo.Rateios, valorTotal, modelo.ValorTotal)
                        .Select(r => new RateioModeloReembolso(r.ContaGerencialId, r.Valor)).ToArray();
                var novoModelo = modelo with
                {
                    ValorTotal = valorTotal,
                    PagadoresIds = request.PagadorId is { } p ? [p] : modelo.PagadoresIds,
                    RecebedorId = request.RecebedorId ?? modelo.RecebedorId,
                    FormaPagamentoId = request.FormaPagamentoId ?? modelo.FormaPagamentoId,
                    DiaVencimento = request.DiaVencimento ?? modelo.DiaVencimento,
                    Rateios = rateiosModelo
                };
                regra.DefinirReembolsoRecorrente(grupoReembolsoId, novoModelo.Serializar());
            }

            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return new PropagacaoReembolsoResponse(
            grupoReembolsoId, escopo, aplicar, itens.Count, liquidadas, itens,
            MontarResumoPropagacao(escopo, itens, liquidadas, aplicar));
    }

    internal static string MontarResumoPropagacao(
        string escopo, IReadOnlyList<ItemPropagacaoReembolso> itens, int liquidadas, bool aplicada)
    {
        var verbo = aplicada ? "alterado(s)" : "será(ão) alterado(s)";
        var meses = string.Join(", ", itens.Select(i => i.Competencia[5..] + "/" + i.Competencia[..4] +
            (i.EditadaIndividualmente ? " (editada individualmente, será sobrescrita)" : "")));
        var texto = escopo == EscopoSoEsta
            ? $"Só esta ocorrência: {itens.Count} reembolso {verbo} ({meses}); as demais e o modelo da recorrência ficam como estão."
            : $"Esta e as futuras em aberto: {itens.Count} reembolso(s) {verbo} — {meses}. O modelo da recorrência também muda: as ocorrências geradas depois já nascem com os valores novos.";
        if (liquidadas > 0)
            texto += $" {liquidadas} reembolso(s) já liquidado(s) não muda(m).";
        return texto;
    }

    /// <summary>Modelo do reembolso recorrente do grupo, para o detalhe (null se o grupo não for recorrente).</summary>
    internal static async Task<ReembolsoRecorrenteInfo?> ObterInfoRecorrenteAsync(
        IAppDbContext db, Guid grupoReembolsoId, CancellationToken cancellationToken)
    {
        var regra = await db.RegrasRecorrencia.AsNoTracking()
            .Where(x => x.GrupoReembolsoRecorrenteId == grupoReembolsoId)
            .Select(x => new { x.Id, x.ReembolsoRecorrenteJson })
            .FirstOrDefaultAsync(cancellationToken);
        if (regra is null) return null;
        var modelo = ModeloReembolsoRecorrente.Ler(regra.ReembolsoRecorrenteJson)!;
        var ids = modelo.PagadoresIds.Concat(modelo.RecebedorId is { } r ? [r] : []).ToArray();
        var nomes = await db.Pessoas.AsNoTracking().Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Nome, cancellationToken);
        return new ReembolsoRecorrenteInfo(
            grupoReembolsoId, regra.Id, modelo.ValorTotal, modelo.DiaVencimento, modelo.DeslocamentoMeses,
            $"{modelo.CompetenciaInicial.Year:D4}-{modelo.CompetenciaInicial.Month:D2}",
            modelo.PagadoresIds, modelo.PagadoresIds.Select(id => nomes.GetValueOrDefault(id, "")).ToArray(),
            modelo.RecebedorId, modelo.RecebedorId is { } rid ? nomes.GetValueOrDefault(rid) : null,
            modelo.FormaPagamentoId, modelo.Rateios.Select(x => x.ContaGerencialId).ToArray(), modelo.Descricao);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Reembolso parcelado igual à compra segue a recorrência: parcela de mês posterior ao atual nasce
    /// Futuro e vira Pendente quando o mês chega (TransicaoStatusFuturoService). Reembolso de parcela
    /// única fica Pendente mesmo vencendo no mês seguinte (igual à conta manual).
    /// </summary>
    internal static Guid StatusInicialParcela(int quantidadeParcelas, DateOnly dataVencimento, DateOnly hoje) =>
        quantidadeParcelas > 1 &&
        (dataVencimento.Year > hoje.Year || (dataVencimento.Year == hoje.Year && dataVencimento.Month > hoje.Month))
            ? StatusConta.FuturoId
            : StatusConta.PendenteId;

    /// <summary>
    /// Responsável (membro) do lado gerado: o informado é validado como na tela; sem informar, herda o
    /// da origem — e se ele não existir mais ou estiver inativo, fica vazio em vez de barrar o reembolso.
    /// </summary>
    private async Task<(Guid? Id, string? Nome)> ResolverResponsavelAsync(
        Guid? informado, Guid? daOrigem, string campo, CancellationToken cancellationToken)
    {
        var id = informado ?? daOrigem;
        if (id is null)
            return (null, null);

        var pessoa = await dbContext.Pessoas
            .Where(x => x.Id == id)
            .Select(x => new { x.Nome, x.Ativo })
            .SingleOrDefaultAsync(cancellationToken);

        if (informado is null)
            return pessoa is { Ativo: true } ? (id, pessoa.Nome) : (null, null);

        if (pessoa is null)
            throw ValidationExceptionFactory.Create(campo, "Responsável do reembolso não encontrado.");
        if (!pessoa.Ativo)
            throw ValidationExceptionFactory.Create(campo,
                $"A pessoa '{pessoa.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");
        return (id, pessoa.Nome);
    }

    private static decimal[] DistribuirValorPorPagador(decimal valorTotal, int quantidade)
    {
        var valores = ParcelamentoHelper.Distribuir(valorTotal, quantidade);
        return valores.ToArray();
    }

    private static IReadOnlyCollection<RateioPlano> ConverterRateios(IReadOnlyList<RateioRequest> rateios) =>
        rateios.Select(r => RateioPlano.Create(r.ContaGerencialId, r.Valor)).ToArray();
}
