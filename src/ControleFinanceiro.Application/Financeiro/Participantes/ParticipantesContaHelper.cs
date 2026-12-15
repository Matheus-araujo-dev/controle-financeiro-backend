using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Participantes;

/// <summary>
/// Conta única dividida (<see cref="ModoDivisaoConta.ContaUnica"/>): validação das pessoas, gravação das
/// cotas por parcela, substituição na edição, cópia para ocorrências de recorrência e leitura.
/// </summary>
public sealed class ParticipantesContaHelper(IAppDbContext dbContext)
{
    public const string CampoPessoas = "PagadoresAdicionaisIds";
    public const string CampoValores = "ValoresPorPagador";
    public const string CampoParticipantes = "Participantes";

    /// <summary>Ids informados, sem vazios e sem repetição, na ordem do request.</summary>
    public static Guid[] Normalizar(IReadOnlyList<Guid>? ids) =>
        ids?.Where(id => id != Guid.Empty).Distinct().ToArray() ?? [];

    /// <summary>Com 2+ pessoas o modo padrão (null) continua sendo uma conta por pessoa.</summary>
    public static bool EhContaUnica(ModoDivisaoConta? modo, int quantidadePessoas) =>
        modo == ModoDivisaoConta.ContaUnica && quantidadePessoas >= 2;

    /// <summary>
    /// Principal da conta única: o informado (que precisa estar na lista) ou o primeiro da lista.
    /// O principal vai para o início, para receber o centavo do arredondamento.
    /// </summary>
    public static (Guid PrincipalId, Guid[] Pessoas, decimal[]? Valores) OrdenarComPrincipal(
        Guid[] pessoas, IReadOnlyList<decimal>? valores, Guid? principalInformado, string campoPrincipal)
    {
        var principal = principalInformado ?? pessoas[0];
        var indice = Array.IndexOf(pessoas, principal);
        if (indice < 0)
            throw ValidationExceptionFactory.Create(
                campoPrincipal, "O responsável principal precisa estar entre as pessoas da divisão.");

        var ordem = Enumerable.Range(0, pessoas.Length).OrderBy(i => i == indice ? 0 : 1).ThenBy(i => i).ToArray();
        var valoresOrdenados = valores is not null && valores.Count == pessoas.Length
            ? ordem.Select(i => valores[i]).ToArray()
            : null;
        return (principal, ordem.Select(i => pessoas[i]).ToArray(), valoresOrdenados);
    }

    /// <summary>
    /// Cotas do total. Valores que somam o valor original (em vez do líquido) são aceitos e
    /// redistribuídos proporcionalmente ao líquido, como na divisão por pessoa.
    /// </summary>
    public static IReadOnlyList<CotaParticipante> DefinirCotas(
        Guid[] pessoas, decimal[]? valores, decimal valorOriginal, decimal valorLiquido, string campoValores = CampoValores)
    {
        try
        {
            if (valores is not null && valorOriginal != valorLiquido && valores.Sum() == valorOriginal && valores.Sum() != 0)
            {
                var referencia = pessoas.Select((p, i) => new CotaParticipante(p, valores[i])).ToArray();
                valores = CotasParticipantes.Proporcionais(referencia, valorOriginal, valorLiquido).Select(x => x.Valor).ToArray();
            }

            return CotasParticipantes.Definir(pessoas, valores, valorLiquido, pessoas[0]);
        }
        catch (ArgumentException ex)
        {
            throw ValidationExceptionFactory.Create(campoValores, ex.Message);
        }
    }

    /// <summary>Todas as pessoas precisam existir e estar ativas.</summary>
    public async Task ValidarPessoasAsync(IReadOnlyCollection<Guid> pessoas, string campo, CancellationToken cancellationToken)
    {
        var encontradas = await dbContext.Pessoas.AsNoTracking()
            .Where(p => pessoas.Contains(p.Id))
            .Select(p => new { p.Id, p.Nome, p.Ativo })
            .ToListAsync(cancellationToken);
        if (encontradas.Count != pessoas.Count)
            throw ValidationExceptionFactory.Create(campo, "Uma das pessoas da divisão não foi encontrada.");
        var inativa = encontradas.FirstOrDefault(p => !p.Ativo);
        if (inativa is not null)
            throw ValidationExceptionFactory.Create(campo,
                $"A pessoa '{inativa.Nome}' está inativa e não pode ser usada em lançamentos. Reative-a no cadastro ou escolha outra pessoa.");
    }

    /// <summary>Cotas de cada parcela, proporcionais ao valor líquido da parcela.</summary>
    public void AdicionarContasPagar(IReadOnlyCollection<ContaPagar> parcelas, IReadOnlyList<CotaParticipante> cotas)
    {
        var total = cotas.Sum(c => c.Valor);
        foreach (var parcela in parcelas)
            dbContext.ParticipantesConta.AddRange(
                CotasParticipantes.Proporcionais(cotas, total, parcela.ValorLiquido)
                    .Select(c => ParticipanteConta.CriarContaPagar(parcela.Id, c, parcela.ValorLiquido)));
    }

    public void AdicionarContasReceber(IReadOnlyCollection<ContaReceber> parcelas, IReadOnlyList<CotaParticipante> cotas)
    {
        var total = cotas.Sum(c => c.Valor);
        foreach (var parcela in parcelas)
            dbContext.ParticipantesConta.AddRange(
                CotasParticipantes.Proporcionais(cotas, total, parcela.ValorLiquido)
                    .Select(c => ParticipanteConta.CriarContaReceber(parcela.Id, c, parcela.ValorLiquido)));
    }

    /// <summary>
    /// Edição: null não altera; vazia remove a divisão; 2+ substitui as cotas (soma = valor líquido).
    /// O principal (pagador da conta) precisa estar na lista.
    /// </summary>
    public Task SubstituirContaPagarAsync(
        ContaPagar conta, IReadOnlyCollection<ParticipanteContaRequest>? participantes, CancellationToken cancellationToken) =>
        SubstituirAsync(conta.Id, null, conta.PagadorId, conta.ValorLiquido, participantes,
            c => ParticipanteConta.CriarContaPagar(conta.Id, c, conta.ValorLiquido), cancellationToken);

    public Task SubstituirContaReceberAsync(
        ContaReceber conta, IReadOnlyCollection<ParticipanteContaRequest>? participantes, CancellationToken cancellationToken) =>
        SubstituirAsync(null, conta.Id, conta.PagadorId, conta.ValorLiquido, participantes,
            c => ParticipanteConta.CriarContaReceber(conta.Id, c, conta.ValorLiquido), cancellationToken);

    private async Task SubstituirAsync(
        Guid? contaPagarId, Guid? contaReceberId, Guid? principalId, decimal valorLiquido,
        IReadOnlyCollection<ParticipanteContaRequest>? participantes,
        Func<CotaParticipante, ParticipanteConta> criar, CancellationToken cancellationToken)
    {
        if (participantes is null)
            return;

        IReadOnlyList<CotaParticipante> cotas = [];
        if (participantes.Count > 0)
        {
            var lista = participantes.ToArray();
            if (!principalId.HasValue)
                throw ValidationExceptionFactory.Create(CampoParticipantes,
                    "Defina o responsável principal da conta antes de dividi-la.");
            var (_, pessoas, valores) = OrdenarComPrincipal(
                lista.Select(p => p.PessoaId).ToArray(), lista.Select(p => p.Valor).ToArray(), principalId, CampoParticipantes);
            try
            {
                cotas = CotasParticipantes.Definir(pessoas, valores, valorLiquido, principalId);
            }
            catch (ArgumentException ex)
            {
                throw ValidationExceptionFactory.Create(CampoParticipantes, ex.Message);
            }

            await ValidarPessoasAsync(pessoas, CampoParticipantes, cancellationToken);
        }

        await RemoverAsync(contaPagarId, contaReceberId, cancellationToken);
        dbContext.ParticipantesConta.AddRange(cotas.Select(criar));
    }

    /// <summary>
    /// Leva as cotas da conta editada (pelos percentuais) para outras contas da mesma série:
    /// parcelas seguintes ou ocorrências futuras da recorrência.
    /// </summary>
    public async Task PropagarContasPagarAsync(
        ContaPagar origem, IReadOnlyCollection<ContaPagar> destinos, IReadOnlyCollection<ParticipanteContaRequest>? participantes,
        CancellationToken cancellationToken)
    {
        if (participantes is null || destinos.Count == 0)
            return;
        var cotas = CotasDaRequisicao(origem.PagadorId, participantes);
        foreach (var destino in destinos)
        {
            await RemoverAsync(destino.Id, null, cancellationToken);
            dbContext.ParticipantesConta.AddRange(
                CotasParticipantes.Proporcionais(cotas, origem.ValorLiquido, destino.ValorLiquido)
                    .Select(c => ParticipanteConta.CriarContaPagar(destino.Id, c, destino.ValorLiquido)));
        }
    }

    public async Task PropagarContasReceberAsync(
        ContaReceber origem, IReadOnlyCollection<ContaReceber> destinos, IReadOnlyCollection<ParticipanteContaRequest>? participantes,
        CancellationToken cancellationToken)
    {
        if (participantes is null || destinos.Count == 0)
            return;
        var cotas = CotasDaRequisicao(origem.PagadorId, participantes);
        foreach (var destino in destinos)
        {
            await RemoverAsync(null, destino.Id, cancellationToken);
            dbContext.ParticipantesConta.AddRange(
                CotasParticipantes.Proporcionais(cotas, origem.ValorLiquido, destino.ValorLiquido)
                    .Select(c => ParticipanteConta.CriarContaReceber(destino.Id, c, destino.ValorLiquido)));
        }
    }

    private static CotaParticipante[] CotasDaRequisicao(Guid? principalId, IReadOnlyCollection<ParticipanteContaRequest> participantes) =>
        participantes
            .OrderBy(p => p.PessoaId == principalId ? 0 : 1)
            .Select(p => new CotaParticipante(p.PessoaId, p.Valor))
            .ToArray();

    /// <summary>
    /// Recorrência: as ocorrências novas copiam as cotas da ocorrência mais recente da regra que
    /// tenha divisão, pelos percentuais aplicados ao novo valor.
    /// </summary>
    public async Task CopiarParaOcorrenciasPagarAsync(Guid regraId, IReadOnlyCollection<ContaPagar> novas, CancellationToken cancellationToken)
    {
        if (novas.Count == 0) return;
        var novasIds = novas.Select(x => x.Id).ToArray();
        var modelo = await (
                from c in dbContext.ContasPagar.AsNoTracking()
                where c.RegraRecorrenciaId == regraId && !novasIds.Contains(c.Id) && c.StatusContaId != StatusConta.CanceladaId
                orderby c.DataVencimento descending
                select new { c.Id, c.PagadorId })
            .FirstOrDefaultAsync(cancellationToken);
        if (modelo is null) return;

        var cotas = await CotasModeloAsync(p => p.ContaPagarId == modelo.Id, modelo.PagadorId, cancellationToken);
        if (cotas.Length == 0) return;
        foreach (var nova in novas)
            dbContext.ParticipantesConta.AddRange(
                CotasParticipantes.Proporcionais(cotas, 0m, nova.ValorLiquido)
                    .Select(c => ParticipanteConta.CriarContaPagar(nova.Id, c, nova.ValorLiquido)));
    }

    public async Task CopiarParaOcorrenciasReceberAsync(Guid regraId, IReadOnlyCollection<ContaReceber> novas, CancellationToken cancellationToken)
    {
        if (novas.Count == 0) return;
        var novasIds = novas.Select(x => x.Id).ToArray();
        var modelo = await (
                from c in dbContext.ContasReceber.AsNoTracking()
                where c.RegraRecorrenciaId == regraId && !novasIds.Contains(c.Id) && c.StatusContaId != StatusConta.CanceladaId
                orderby c.DataVencimento descending
                select new { c.Id, c.PagadorId })
            .FirstOrDefaultAsync(cancellationToken);
        if (modelo is null) return;

        var cotas = await CotasModeloAsync(p => p.ContaReceberId == modelo.Id, modelo.PagadorId, cancellationToken);
        if (cotas.Length == 0) return;
        foreach (var nova in novas)
            dbContext.ParticipantesConta.AddRange(
                CotasParticipantes.Proporcionais(cotas, 0m, nova.ValorLiquido)
                    .Select(c => ParticipanteConta.CriarContaReceber(nova.Id, c, nova.ValorLiquido)));
    }

    /// <summary>Cotas do modelo só com o percentual (valor de referência zero = usa o percentual).</summary>
    private async Task<CotaParticipante[]> CotasModeloAsync(
        System.Linq.Expressions.Expression<Func<ParticipanteConta, bool>> filtro, Guid? principalId, CancellationToken cancellationToken)
    {
        var participantes = await dbContext.ParticipantesConta.AsNoTracking().Where(filtro)
            .Select(p => new { p.PessoaId, p.Percentual })
            .ToListAsync(cancellationToken);
        return participantes
            .OrderBy(p => p.PessoaId == principalId ? 0 : 1)
            .ThenBy(p => p.PessoaId)
            .Select(p => new CotaParticipante(p.PessoaId, 0m, p.Percentual))
            .ToArray();
    }

    private async Task RemoverAsync(Guid? contaPagarId, Guid? contaReceberId, CancellationToken cancellationToken)
    {
        var existentes = contaPagarId.HasValue
            ? await dbContext.ParticipantesConta.Where(p => p.ContaPagarId == contaPagarId).ToListAsync(cancellationToken)
            : await dbContext.ParticipantesConta.Where(p => p.ContaReceberId == contaReceberId).ToListAsync(cancellationToken);
        var pendentes = dbContext.ParticipantesConta.Local
            .Where(p => (contaPagarId.HasValue && p.ContaPagarId == contaPagarId) ||
                        (contaReceberId.HasValue && p.ContaReceberId == contaReceberId))
            .Where(p => !existentes.Contains(p))
            .ToList();
        dbContext.ParticipantesConta.RemoveRange(existentes);
        dbContext.ParticipantesConta.RemoveRange(pendentes);
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyCollection<ParticipanteContaResponse>>> CarregarContasPagarAsync(
        IReadOnlyCollection<Guid> contaIds, CancellationToken cancellationToken)
    {
        if (contaIds.Count == 0) return new Dictionary<Guid, IReadOnlyCollection<ParticipanteContaResponse>>();
        var linhas = await (
                from p in dbContext.ParticipantesConta.AsNoTracking()
                join pessoa in dbContext.Pessoas.AsNoTracking() on p.PessoaId equals pessoa.Id into pessoas
                from pessoa in pessoas.DefaultIfEmpty()
                where p.ContaPagarId.HasValue && contaIds.Contains(p.ContaPagarId.Value)
                select new { ContaId = p.ContaPagarId!.Value, p.PessoaId, Nome = pessoa != null ? pessoa.Nome : null, p.Valor, p.Percentual })
            .ToListAsync(cancellationToken);
        return Agrupar(linhas.Select(l => (l.ContaId, l.PessoaId, (string?)l.Nome, l.Valor, l.Percentual)));
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyCollection<ParticipanteContaResponse>>> CarregarContasReceberAsync(
        IReadOnlyCollection<Guid> contaIds, CancellationToken cancellationToken)
    {
        if (contaIds.Count == 0) return new Dictionary<Guid, IReadOnlyCollection<ParticipanteContaResponse>>();
        var linhas = await (
                from p in dbContext.ParticipantesConta.AsNoTracking()
                join pessoa in dbContext.Pessoas.AsNoTracking() on p.PessoaId equals pessoa.Id into pessoas
                from pessoa in pessoas.DefaultIfEmpty()
                where p.ContaReceberId.HasValue && contaIds.Contains(p.ContaReceberId.Value)
                select new { ContaId = p.ContaReceberId!.Value, p.PessoaId, Nome = pessoa != null ? pessoa.Nome : null, p.Valor, p.Percentual })
            .ToListAsync(cancellationToken);
        return Agrupar(linhas.Select(l => (l.ContaId, l.PessoaId, (string?)l.Nome, l.Valor, l.Percentual)));
    }

    private static Dictionary<Guid, IReadOnlyCollection<ParticipanteContaResponse>> Agrupar(
        IEnumerable<(Guid ContaId, Guid PessoaId, string? Nome, decimal Valor, decimal Percentual)> linhas) =>
        linhas
            .GroupBy(l => l.ContaId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyCollection<ParticipanteContaResponse>)g
                    .OrderByDescending(l => l.Valor)
                    .ThenBy(l => l.Nome)
                    .Select(l => new ParticipanteContaResponse(l.PessoaId, l.Nome ?? "Pessoa removida", l.Valor, l.Percentual))
                    .ToArray());
}
