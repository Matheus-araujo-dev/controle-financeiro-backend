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
}

public sealed class ReembolsoAppService(
    IAppDbContext dbContext,
    ILookupCacheService lookupCache,
    IClock clock) : IReembolsoAppService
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

        // Recebedor (membro que recebe): o informado ou, por padrão, o pagador/responsável da origem.
        var (recebedorId, recebedorNome) = await ResolverResponsavelAsync(
            request.RecebedorId, contaOrigem.PagadorId, "RecebedorId", cancellationToken);
        var hoje = DataReferencia.Hoje(clock);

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
                var dataVenc = request.ParcelarIgual ? pagarParcela.DataVencimento : request.DataVencimento;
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

        await dbContext.SaveChangesAsync(cancellationToken);

        // ── Construir response ────────────────────────────────────────────────
        var resumos = todasContasReceber.Select(cr => new ReembolsoContaResumo(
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

        return new CriarReembolsoContaPagarResponse(grupoReembolsoId, resumos);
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
