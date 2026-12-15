using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Common.Lixeira;

/// <summary>
/// Exclusão (para a lixeira) de lançamentos, itens de fatura, categorias e recorrências. As travas
/// são as do histórico financeiro: o que já movimentou dinheiro ou está amarrado a outro registro
/// não sai — o caminho é estornar/cancelar/inativar.
/// </summary>
public sealed class ExclusaoLancamentoService(IAppDbContext db, ContaPagarSharedHelper helperPagar, IClock clock)
{
    private static readonly Guid[] StatusComPagamento = [StatusConta.LiquidadaId, StatusConta.ParcialId];

    public async Task<bool> ExcluirContaPagarAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = await db.ContasPagar.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null)
            return false;

        if (StatusComPagamento.Contains(conta.StatusContaId))
            throw ValidationExceptionFactory.Create("Status", "Conta com pagamento não pode ser excluída: estorne a liquidação antes.");
        if (conta.PlanoId.HasValue)
            throw ValidationExceptionFactory.Create("PlanoId", "Parcela de plano não pode ser excluída: cancele-a pelo plano.");
        if (conta.ContaVinculadaId.HasValue || conta.GrupoReembolsoId.HasValue)
            throw ValidationExceptionFactory.Create("ContaVinculadaId", "Conta com conta vinculada ou reembolso não pode ser excluída: cancele-a.");
        if (await db.MovimentacoesFinanceiras.AnyAsync(m => m.ContaPagarId == id, cancellationToken))
            throw ValidationExceptionFactory.Create("Status", "Conta com movimentação financeira não pode ser excluída: cancele-a.");
        if (await db.ItensConciliacao.AnyAsync(i => i.ContaPagarVinculadaId == id, cancellationToken))
            throw ValidationExceptionFactory.Create("Conciliacao", "Conta vinculada a uma conciliação não pode ser excluída.");
        if (conta.CartaoId.HasValue)
            await helperPagar.BloquearSeFaturaFechadaOuPagaAsync([conta], cancellationToken);

        conta.MoverParaLixeira(clock.UtcNow, Guid.NewGuid());
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> ExcluirContaReceberAsync(Guid id, CancellationToken cancellationToken)
    {
        var conta = await db.ContasReceber.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (conta is null)
            return false;

        if (StatusComPagamento.Contains(conta.StatusContaId))
            throw ValidationExceptionFactory.Create("Status", "Conta com recebimento não pode ser excluída: estorne a liquidação antes.");
        if (conta.ContaVinculadaId.HasValue || conta.GrupoReembolsoId.HasValue)
            throw ValidationExceptionFactory.Create("ContaVinculadaId", "Conta com conta vinculada ou reembolso não pode ser excluída: cancele-a.");
        if (await db.MovimentacoesFinanceiras.AnyAsync(m => m.ContaReceberId == id, cancellationToken))
            throw ValidationExceptionFactory.Create("Status", "Conta com movimentação financeira não pode ser excluída: cancele-a.");

        conta.MoverParaLixeira(clock.UtcNow, Guid.NewGuid());
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Categoria (conta gerencial) sem uso: com qualquer vínculo, recusa e orienta inativar.</summary>
    public async Task<bool> ExcluirCategoriaAsync(Guid id, CancellationToken cancellationToken)
    {
        var categoria = await db.ContasGerenciais.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (categoria is null)
            return false;

        var vinculos = new List<string>();
        async Task Somar(string rotulo, Task<int> contagem)
        {
            var total = await contagem;
            if (total > 0) vinculos.Add($"{total} {rotulo}");
        }

        await Somar("subcategoria(s)", db.ContasGerenciais.CountAsync(x => x.ContaPaiId == id, cancellationToken));
        await Somar("lançamento(s)", db.RateiosContaGerencial.CountAsync(r => r.ContaGerencialId == id &&
            ((r.ContaPagarId != null && db.ContasPagar.Any(c => c.Id == r.ContaPagarId)) ||
             (r.ContaReceberId != null && db.ContasReceber.Any(c => c.Id == r.ContaReceberId))), cancellationToken));
        await Somar("meta(s) de orçamento", db.MetasOrcamento.CountAsync(x => x.ContaGerencialId == id, cancellationToken));
        await Somar("plano(s)", db.Planos.CountAsync(x => x.ContaGerencialId == id, cancellationToken));
        await Somar("compra(s) planejada(s)", db.ComprasPlanejadas.CountAsync(x => x.ContaGerencialId == id, cancellationToken));
        await Somar("pessoa(s) com esta categoria padrão", db.Pessoas.CountAsync(
            x => x.ContaGerencialDespesaId == id || x.ContaGerencialReceitaId == id, cancellationToken));
        await Somar("categoria(s) contrária(s)", db.ContasGerenciais.CountAsync(x => x.ContaGerencialContrariaId == id, cancellationToken));
        var idTexto = id.ToString();
        await Somar("regra(s) de recorrência", db.RegrasRecorrencia.CountAsync(x => x.TemplateJson.Contains(idTexto), cancellationToken));
        if (categoria.EhPadraoRecebimentoFaturaCartao)
            vinculos.Add("padrão de recebimento de fatura de cartão");

        if (vinculos.Count > 0)
            throw ValidationExceptionFactory.Create("ContaGerencialId",
                $"A categoria '{categoria.Descricao}' não pode ser excluída porque tem vínculos: {string.Join(", ", vinculos)}. " +
                "Inative-a para ela sair das opções sem apagar o histórico.");

        categoria.MoverParaLixeira(clock.UtcNow, Guid.NewGuid());
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Recorrência vai para a lixeira com as ocorrências ainda por vir (em aberto, vencimento de hoje
    /// em diante); as passadas e as pagas ficam, como histórico. Restaurar a regra devolve todas.
    /// </summary>
    public async Task<int?> ExcluirRecorrenciaAsync(Guid id, CancellationToken cancellationToken)
    {
        var regra = await db.RegrasRecorrencia.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (regra is null)
            return null;

        var hoje = DataReferencia.Hoje(clock);
        var abertas = new[] { StatusConta.PendenteId, StatusConta.FuturoId, StatusConta.EmFaturaId };
        var pagar = await db.ContasPagar
            .Where(x => x.RegraRecorrenciaId == id && abertas.Contains(x.StatusContaId) && x.DataVencimento >= hoje)
            .ToListAsync(cancellationToken);
        var receber = await db.ContasReceber
            .Where(x => x.RegraRecorrenciaId == id && abertas.Contains(x.StatusContaId) && x.DataVencimento >= hoje)
            .ToListAsync(cancellationToken);
        var comCartao = pagar.Where(x => x.CartaoId.HasValue).ToList();
        if (comCartao.Count > 0)
            await helperPagar.BloquearSeFaturaFechadaOuPagaAsync(comCartao, cancellationToken);

        var agora = clock.UtcNow;
        var exclusaoId = Guid.NewGuid();
        regra.MoverParaLixeira(agora, exclusaoId);
        foreach (var conta in pagar)
            conta.MoverParaLixeira(agora, exclusaoId);
        foreach (var conta in receber)
            conta.MoverParaLixeira(agora, exclusaoId);

        await db.SaveChangesAsync(cancellationToken);
        return pagar.Count + receber.Count;
    }
}
