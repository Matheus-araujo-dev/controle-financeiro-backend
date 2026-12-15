using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.Planos;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Planos;

public sealed class PlanoAppService(IAppDbContext dbContext, IClock clock)
{
    public async Task<PlanoResumoResponse> CriarAsync(
        CriarPlanoRequest request,
        CancellationToken cancellationToken)
    {
        if (!await dbContext.ContasBancarias.AnyAsync(x => x.Id == request.ContaBancariaCaixaId, cancellationToken))
            throw ValidationExceptionFactory.Create("ContaBancariaCaixaId", "Conta bancária não encontrada.");

        await ValidarFksContaPagarAsync(request.FormaPagamentoId, request.RecebedorId, request.ContaGerencialId, cancellationToken);

        var plano = Plano.Criar(
            request.Nome,
            request.Descricao,
            request.ValorMensal,
            request.NumParcelas,
            request.ContaBancariaCaixaId);

        plano.ConfigurarContaPagar(request.FormaPagamentoId, request.RecebedorId, request.ContaGerencialId);

        dbContext.Planos.Add(plano);
        await dbContext.SaveChangesAsync(cancellationToken);

        return await ProjetarAsync(plano.Id, cancellationToken)
            ?? throw new InvalidOperationException("Falha ao carregar plano criado.");
    }

    public async Task<PlanoResumoResponse?> AtualizarAsync(
        Guid id,
        AtualizarPlanoRequest request,
        CancellationToken cancellationToken)
    {
        var plano = await dbContext.Planos
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (plano is null) return null;

        await ValidarFksContaPagarAsync(request.FormaPagamentoId, request.RecebedorId, request.ContaGerencialId, cancellationToken);

        plano.Atualizar(request.Nome, request.Descricao, request.ValorMensal, request.NumParcelas);
        plano.ConfigurarContaPagar(request.FormaPagamentoId, request.RecebedorId, request.ContaGerencialId);
        await dbContext.SaveChangesAsync(cancellationToken);

        return await ProjetarAsync(id, cancellationToken);
    }

    public async Task<PlanoListResponse> ListarAsync(
        PlanoListQuery query,
        CancellationToken cancellationToken)
    {
        var q = dbContext.Planos.AsQueryable();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            // LOG-26: busca sem diferenciar maiúsculas, como nas demais listagens.
            var termo = query.Search.Trim().ToLower();
            q = q.Where(x => x.Nome.ToLower().Contains(termo));
        }

        if (query.ContaBancariaCaixaId.HasValue)
            q = q.Where(x => x.ContaBancariaCaixaId == query.ContaBancariaCaixaId.Value);

        if (query.Cancelado.HasValue)
            q = q.Where(x => x.Cancelado == query.Cancelado.Value);

        var total = await q.CountAsync(cancellationToken);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var page = Math.Max(1, query.Page);
        var totalPages = (int)Math.Ceiling(total / (double)pageSize);

        // Uma consulta para a página inteira, com o nome da conta caixa por join (PERF-06).
        var items = await Projetar(q
                .OrderByDescending(x => x.CreatedAtUtc)
                .ThenBy(x => x.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize))
            .ToListAsync(cancellationToken);

        return new PlanoListResponse(items, page, pageSize, total, totalPages);
    }

    public async Task<PlanoResumoResponse?> ObterPorIdAsync(
        Guid id,
        CancellationToken cancellationToken)
        => await ProjetarAsync(id, cancellationToken);

    public async Task<PlanoResumoResponse?> AdiantarParcelaAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var plano = await dbContext.Planos
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (plano is null) return null;

        if (plano.Cancelado)
            throw ValidationExceptionFactory.Create("Id", "Plano cancelado não aceita novas parcelas.");

        if (plano.Concluido)
            throw ValidationExceptionFactory.Create("Id", "Plano já está concluído.");

        // R2-BE-08: com conta a pagar configurada, o aporte só conta quando a conta for paga.
        var geraConta = plano.FormaPagamentoId.HasValue && plano.RecebedorId.HasValue && plano.ContaGerencialId.HasValue;
        plano.AdiantarParcela(aporteNoPagamento: geraConta);

        if (plano.FormaPagamentoId.HasValue && plano.RecebedorId.HasValue && plano.ContaGerencialId.HasValue)
        {
            var hoje = DataReferencia.Hoje(clock);
            var descricao = $"{plano.Nome} - Parcela {plano.ParcelasPagas}/{plano.NumParcelas}";
            var rateio = RateioPlano.Create(plano.ContaGerencialId.Value, plano.ValorMensal);
            var conta = ContaPagar.Criar(
                numeroDocumento: null,
                dataEmissao: hoje,
                pagadorId: null,
                recebedorId: plano.RecebedorId.Value,
                dataVencimento: hoje,
                formaPagamentoId: plano.FormaPagamentoId.Value,
                cartaoId: null,
                contaBancariaId: null,
                valorOriginal: plano.ValorMensal,
                valorDesconto: 0,
                valorJuros: 0,
                valorMulta: 0,
                quantidadeParcelas: 1,
                numeroParcela: 1,
                grupoParcelamentoId: null,
                origemCompraPlanejadaId: null,
                descricao: descricao,
                observacao: null,
                statusContaId: StatusConta.PendenteId,
                ehRecorrente: false,
                regraRecorrenciaId: null,
                origem: OrigemLancamento.Plano,
                rateios: [rateio]);
            conta.AtribuirFamilia(plano.FamiliaId);
            conta.VincularPlano(plano.Id);
            dbContext.ContasPagar.Add(conta);
            dbContext.RateiosContaGerencial.AddRange(conta.Rateios);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return await ProjetarAsync(id, cancellationToken);
    }

    public async Task<PlanoResumoResponse?> RetirarDinheiroAsync(
        Guid id,
        RetirarDinheiroRequest request,
        CancellationToken cancellationToken)
    {
        var plano = await dbContext.Planos
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (plano is null) return null;

        if (plano.Cancelado)
            throw ValidationExceptionFactory.Create("Id", "Plano cancelado não aceita retiradas.");

        plano.RetirarDinheiro(request.Valor);
        await dbContext.SaveChangesAsync(cancellationToken);

        return await ProjetarAsync(id, cancellationToken);
    }

    public async Task<PlanoResumoResponse?> CancelarAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var plano = await dbContext.Planos
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (plano is null) return null;

        if (plano.Cancelado)
            throw ValidationExceptionFactory.Create("Id", "Plano já está cancelado.");

        plano.Cancelar();

        // R2-BE-08: as contas das parcelas ainda em aberto são canceladas junto (e a parcela volta);
        // as já pagas ficam, com o aporte contado.
        var contasEmAberto = await dbContext.ContasPagar
            .Where(c => c.PlanoId == id
                && (c.StatusContaId == StatusConta.PendenteId || c.StatusContaId == StatusConta.VencidaId))
            .ToListAsync(cancellationToken);
        foreach (var conta in contasEmAberto)
        {
            conta.Cancelar();
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return await ProjetarAsync(id, cancellationToken);
    }

    private Task<PlanoResumoResponse?> ProjetarAsync(
        Guid id,
        CancellationToken cancellationToken)
        => Projetar(dbContext.Planos.Where(x => x.Id == id)).SingleOrDefaultAsync(cancellationToken);

    private IQueryable<PlanoResumoResponse> Projetar(IQueryable<Plano> planos)
    {
        return planos
            .Join(dbContext.ContasBancarias,
                p => p.ContaBancariaCaixaId,
                c => c.Id,
                (p, c) => new PlanoResumoResponse(
                    p.Id,
                    p.Nome,
                    p.Descricao,
                    p.ValorMensal,
                    p.NumParcelas,
                    p.ContaBancariaCaixaId,
                    c.Nome,
                    p.FormaPagamentoId,
                    p.RecebedorId,
                    p.ContaGerencialId,
                    p.ParcelasPagas,
                    p.TotalRetirado,
                    p.ValorMensal * p.NumParcelas,
                    p.TotalAportado - p.TotalRetirado,
                    p.ParcelasPagas >= p.NumParcelas,
                    p.Cancelado,
                    p.CreatedAtUtc));
    }

    /// <summary>
    /// R2-BE-08: as mesmas regras da criação de conta a pagar pela tela — o recebedor precisa estar
    /// marcado como recebedor e a conta gerencial tem de ser lançável (filha) e de despesa. Sem isso
    /// o plano gerava, a cada parcela, uma conta que a tela não deixaria criar.
    /// </summary>
    private async Task ValidarFksContaPagarAsync(
        Guid? formaPagamentoId,
        Guid? recebedorId,
        Guid? contaGerencialId,
        CancellationToken cancellationToken)
    {
        if (formaPagamentoId.HasValue)
        {
            var forma = await dbContext.FormasPagamento.AsNoTracking()
                .Where(x => x.Id == formaPagamentoId.Value)
                .Select(x => new { x.EhCartao })
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw ValidationExceptionFactory.Create("FormaPagamentoId", "Forma de pagamento não encontrada.");
            if (forma.EhCartao)
                throw ValidationExceptionFactory.Create("FormaPagamentoId", "A parcela do plano não pode usar forma de pagamento de cartão.");
        }

        if (recebedorId.HasValue)
        {
            var recebedor = await dbContext.Pessoas.AsNoTracking()
                .Where(x => x.Id == recebedorId.Value)
                .Select(x => new { x.Nome, x.Ativo, x.EhRecebedor })
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw ValidationExceptionFactory.Create("RecebedorId", "Recebedor não encontrado.");
            if (!recebedor.Ativo)
                throw ValidationExceptionFactory.Create("RecebedorId",
                    $"A pessoa '{recebedor.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");
            if (!recebedor.EhRecebedor)
                throw ValidationExceptionFactory.Create("RecebedorId", "A pessoa selecionada não está marcada como recebedor.");
        }

        if (contaGerencialId.HasValue)
        {
            await ContaGerencialLancamentoValidator.ValidarContasLancaveisPorTipoAsync(
                dbContext,
                [contaGerencialId.Value],
                TipoContaGerencial.Despesa,
                "ContaGerencialId",
                "Conta gerencial não encontrada.",
                "Somente contas gerenciais filhas podem ser usadas no plano.",
                "O plano aceita apenas conta gerencial de despesa.",
                cancellationToken);
        }
    }
}
