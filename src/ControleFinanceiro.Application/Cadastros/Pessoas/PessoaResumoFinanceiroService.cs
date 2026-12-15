using ControleFinanceiro.Application.Financeiro.Participantes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Cadastros.Pessoas;

public sealed class PessoaResumoFinanceiroService(IAppDbContext dbContext, IClock clock)
{
    public async Task<PessoaResumoFinanceiroResponse?> ObterResumoAsync(Guid pessoaId, CancellationToken cancellationToken)
    {
        var pessoa = await dbContext.Pessoas.AsNoTracking()
            .Where(p => p.Id == pessoaId)
            .Select(p => new { p.Id, p.Nome })
            .SingleOrDefaultAsync(cancellationToken);

        if (pessoa is null) return null;

        var hoje = DataReferencia.Hoje(clock);

        var contasPagar = await dbContext.ContasPagar.AsNoTracking()
            .Where(c => c.RecebedorId == pessoaId && c.StatusContaId != StatusConta.CanceladaId)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                TotalPendente = g.Where(c => c.StatusContaId != StatusConta.LiquidadaId && c.StatusContaId != StatusConta.EmFaturaId)
                    .Sum(c => (decimal?)c.ValorLiquido) ?? 0m,
                TotalLiquidado = g.Where(c => c.StatusContaId == StatusConta.LiquidadaId)
                    .Sum(c => (decimal?)c.ValorLiquido) ?? 0m,
                TotalVencido = g.Where(c => c.StatusContaId != StatusConta.LiquidadaId && c.StatusContaId != StatusConta.EmFaturaId && c.DataVencimento < hoje)
                    .Sum(c => (decimal?)c.ValorLiquido) ?? 0m,
                QuantidadeTotal = g.Count()
            })
            .SingleOrDefaultAsync(cancellationToken);

        // Conta a receber em que a pessoa é pagadora; em conta única dividida entra só a cota dela.
        var receberDaPessoa = await CotasPorPessoa.PorPagador(dbContext,
                dbContext.ContasReceber.AsNoTracking().Where(c => c.StatusContaId != StatusConta.CanceladaId))
            .Where(l => l.PessoaId == pessoaId)
            .ToListAsync(cancellationToken);
        var contasReceber = receberDaPessoa.Count == 0 ? null : new
        {
            TotalPendente = receberDaPessoa.Where(c => c.StatusContaId != StatusConta.LiquidadaId).Sum(c => c.Valor),
            TotalRecebido = receberDaPessoa.Where(c => c.StatusContaId == StatusConta.LiquidadaId).Sum(c => c.Valor),
            TotalVencido = receberDaPessoa.Where(c => c.StatusContaId != StatusConta.LiquidadaId && c.DataVencimento < hoje).Sum(c => c.Valor),
            QuantidadeTotal = receberDaPessoa.Count
        };

        var reembolsoPendente = await dbContext.ContasReceber.AsNoTracking()
            .Where(c => c.PagadorId == pessoaId
                && c.GrupoReembolsoId != null
                && c.StatusContaId != StatusConta.LiquidadaId
                && c.StatusContaId != StatusConta.CanceladaId)
            .SumAsync(c => (decimal?)c.ValorLiquido, cancellationToken) ?? 0m;

        // API-13 (frontend): as duas direções, do ponto de vista da pessoa. Pagadora (de conta a pagar
        // ou a receber) = a pessoa deve; recebedora = a pessoa tem a receber. Compras "Em fatura" ficam
        // fora (a obrigação é a conta da fatura). Na conta única dividida, a pagadora conta a sua cota.
        var pagarAbertas = dbContext.ContasPagar.AsNoTracking()
            .Where(c => c.StatusContaId != StatusConta.CanceladaId && c.StatusContaId != StatusConta.EmFaturaId);
        var receberAbertas = dbContext.ContasReceber.AsNoTracking()
            .Where(c => c.StatusContaId != StatusConta.CanceladaId);
        var pagadoraPagar = await CotasPorPessoa.PorPagador(dbContext, pagarAbertas)
            .Where(l => l.PessoaId == pessoaId).ToListAsync(cancellationToken);
        var pagadoraReceber = receberDaPessoa;
        var recebedoraPagar = await pagarAbertas.Where(c => c.RecebedorId == pessoaId)
            .Select(c => new LinhaCotaPessoa { ContaId = c.Id, Valor = c.ValorLiquido, StatusContaId = c.StatusContaId, DataVencimento = c.DataVencimento, Descricao = c.Descricao })
            .ToListAsync(cancellationToken);
        var recebedoraReceber = await receberAbertas.Where(c => c.RecebedorId == pessoaId)
            .Select(c => new LinhaCotaPessoa { ContaId = c.Id, Valor = c.ValorLiquido, StatusContaId = c.StatusContaId, DataVencimento = c.DataVencimento, Descricao = c.Descricao })
            .ToListAsync(cancellationToken);

        static PessoaResumoDirecaoResponse Somar(IReadOnlyCollection<LinhaCotaPessoa> linhas, DateOnly hoje) => new(
            linhas.Where(c => c.StatusContaId != StatusConta.LiquidadaId).Sum(c => c.Valor),
            linhas.Where(c => c.StatusContaId == StatusConta.LiquidadaId).Sum(c => c.Valor),
            linhas.Where(c => c.StatusContaId != StatusConta.LiquidadaId && c.DataVencimento < hoje).Sum(c => c.Valor),
            linhas.Count);

        static string Situacao(LinhaCotaPessoa c, DateOnly hoje, string liquidada) =>
            c.StatusContaId == StatusConta.LiquidadaId ? liquidada : c.DataVencimento < hoje ? "Vencida" : "Pendente";

        // Últimas contas (a pagar e a receber) em que a pessoa aparece; o valor é a cota dela quando dividida.
        var pagarPessoa = await CotasPorPessoa.PorPagador(dbContext,
                dbContext.ContasPagar.AsNoTracking().Where(c => c.StatusContaId != StatusConta.CanceladaId))
            .Where(l => l.PessoaId == pessoaId).ToListAsync(cancellationToken);
        var pagarComoRecebedora = await dbContext.ContasPagar.AsNoTracking()
            .Where(c => c.RecebedorId == pessoaId && c.StatusContaId != StatusConta.CanceladaId)
            .OrderByDescending(c => c.DataVencimento).Take(10)
            .Select(c => new LinhaCotaPessoa { ContaId = c.Id, Valor = c.ValorLiquido, StatusContaId = c.StatusContaId, DataVencimento = c.DataVencimento, Descricao = c.Descricao })
            .ToListAsync(cancellationToken);
        var receberComoRecebedora = await receberAbertas.Where(c => c.RecebedorId == pessoaId)
            .OrderByDescending(c => c.DataVencimento).Take(10)
            .Select(c => new LinhaCotaPessoa { ContaId = c.Id, Valor = c.ValorLiquido, StatusContaId = c.StatusContaId, DataVencimento = c.DataVencimento, Descricao = c.Descricao })
            .ToListAsync(cancellationToken);

        var contasRecentes = pagarPessoa
                .Select(c => new PessoaContaResumoResponse(c.ContaId, "ContaPagar", c.Descricao, c.DataVencimento, c.Valor, Situacao(c, hoje, "Liquidada"), "APagar"))
            .Concat(pagarComoRecebedora.Where(c => pagarPessoa.All(x => x.ContaId != c.ContaId))
                .Select(c => new PessoaContaResumoResponse(c.ContaId, "ContaPagar", c.Descricao, c.DataVencimento, c.Valor, Situacao(c, hoje, "Liquidada"), "AReceber")))
            .Concat(receberDaPessoa
                .Select(c => new PessoaContaResumoResponse(c.ContaId, "ContaReceber", c.Descricao, c.DataVencimento, c.Valor, Situacao(c, hoje, "Recebida"), "APagar")))
            .Concat(receberComoRecebedora.Where(c => receberDaPessoa.All(x => x.ContaId != c.ContaId))
                .Select(c => new PessoaContaResumoResponse(c.ContaId, "ContaReceber", c.Descricao, c.DataVencimento, c.Valor, Situacao(c, hoje, "Recebida"), "AReceber")))
            .OrderByDescending(c => c.DataVencimento)
            .Take(10)
            .ToArray();

        return new PessoaResumoFinanceiroResponse(
            pessoaId,
            pessoa.Nome,
            contasPagar?.TotalPendente ?? 0m,
            contasPagar?.TotalLiquidado ?? 0m,
            contasPagar?.TotalVencido ?? 0m,
            contasPagar?.QuantidadeTotal ?? 0,
            contasReceber?.TotalPendente ?? 0m,
            contasReceber?.TotalRecebido ?? 0m,
            contasReceber?.TotalVencido ?? 0m,
            contasReceber?.QuantidadeTotal ?? 0,
            reembolsoPendente,
            contasRecentes,
            Somar([.. pagadoraPagar, .. pagadoraReceber], hoje),
            Somar([.. recebedoraPagar, .. recebedoraReceber], hoje));
    }
}