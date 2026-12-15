using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.ContasPagar;

/// <summary>
/// Código de pagamento das contas a pagar: interpreta o que o usuário informou e monta o código
/// efetivo (o da conta ou, sem ele, a chave Pix padrão do recebedor).
/// </summary>
public sealed class CodigoPagamentoContaHelper(IAppDbContext dbContext)
{
    public const string OrigemConta = "CONTA";
    public const string OrigemPessoa = "PESSOA";

    public static string TipoContrato(TipoCodigoPagamento tipo) => tipo switch
    {
        TipoCodigoPagamento.PixCopiaECola => "PIX_COPIA_E_COLA",
        TipoCodigoPagamento.ChavePix => "CHAVE_PIX",
        TipoCodigoPagamento.BoletoBancario => "BOLETO_BANCARIO",
        TipoCodigoPagamento.BoletoArrecadacao => "BOLETO_ARRECADACAO",
        _ => tipo.ToString()
    };

    /// <summary>
    /// Interpreta o código informado: nulo ou vazio é "sem código" (retorna nulo); inválido lança
    /// <see cref="ArgumentException"/> com a mensagem para o usuário.
    /// </summary>
    public static CodigoPagamento? Interpretar(string? codigo) =>
        string.IsNullOrWhiteSpace(codigo) ? null : CodigoPagamento.Analisar(codigo);

    public static CodigoPagamentoAnaliseResponse Analisar(string? codigo, DateOnly referencia)
    {
        if (!CodigoPagamento.TentarAnalisar(codigo, out var resultado, out var erro))
            return new CodigoPagamentoAnaliseResponse(false, null, null, null, null, null, null, erro);
        return new CodigoPagamentoAnaliseResponse(
            true,
            resultado!.Valor,
            TipoContrato(resultado.Tipo),
            CodigoPagamento.DescreverTipo(resultado.Tipo),
            resultado.ObterValor(),
            resultado.ObterVencimento(referencia),
            resultado.ObterNomeRecebedor(),
            null);
    }

    public static CodigoPagamentoResponse Montar(
        string? codigo, TipoCodigoPagamento? tipo, PessoaChavePix? chavePadraoRecebedor)
    {
        var tipoTexto = tipo.HasValue ? TipoContrato(tipo.Value) : null;
        var tipoDescricao = tipo.HasValue ? CodigoPagamento.DescreverTipo(tipo.Value) : null;
        if (!string.IsNullOrEmpty(codigo))
            return new CodigoPagamentoResponse(codigo, tipoTexto, tipoDescricao, codigo, tipoTexto, tipoDescricao, OrigemConta);
        if (chavePadraoRecebedor is null)
            return new CodigoPagamentoResponse(null, null, null, null, null, null, null);
        var chave = FormatarChavePessoa(chavePadraoRecebedor);
        return new CodigoPagamentoResponse(
            null, null, null,
            chave,
            TipoContrato(TipoCodigoPagamento.ChavePix),
            CodigoPagamento.DescreverTipo(TipoCodigoPagamento.ChavePix),
            OrigemPessoa);
    }

    /// <summary>Telefone guardado só com dígitos ganha o "+55" que o Pix espera.</summary>
    private static string FormatarChavePessoa(PessoaChavePix chave) =>
        chave.Tipo == TipoChavePix.Telefone && !chave.Chave.StartsWith('+')
            ? (chave.Chave.Length <= 11 ? "+55" + chave.Chave : "+" + chave.Chave)
            : chave.Chave;

    /// <summary>Código de pagamento (próprio e efetivo) de cada conta, em lote.</summary>
    public async Task<IReadOnlyDictionary<Guid, CodigoPagamentoResponse>> CarregarAsync(
        IReadOnlyCollection<Guid> contaIds, CancellationToken cancellationToken)
    {
        if (contaIds.Count == 0) return new Dictionary<Guid, CodigoPagamentoResponse>();
        var ids = contaIds.Distinct().ToArray();
        var contas = await dbContext.ContasPagar.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.CodigoPagamento, x.TipoCodigoPagamento, x.RecebedorId })
            .ToArrayAsync(cancellationToken);
        var recebedores = contas.Where(x => x.CodigoPagamento == null).Select(x => x.RecebedorId).Distinct().ToArray();
        var padroes = await ChavesPadraoAsync(recebedores, cancellationToken);
        return contas.ToDictionary(
            x => x.Id,
            x => Montar(x.CodigoPagamento, x.TipoCodigoPagamento, padroes.GetValueOrDefault(x.RecebedorId)));
    }

    public async Task<IReadOnlyDictionary<Guid, PessoaChavePix>> ChavesPadraoAsync(
        IReadOnlyCollection<Guid> pessoaIds, CancellationToken cancellationToken)
    {
        if (pessoaIds.Count == 0) return new Dictionary<Guid, PessoaChavePix>();
        var ids = pessoaIds.ToArray();
        var chaves = await dbContext.PessoasChavesPix.AsNoTracking()
            .Where(x => ids.Contains(x.PessoaId))
            .ToArrayAsync(cancellationToken);
        return chaves
            .GroupBy(x => x.PessoaId)
            .Select(g => g.FirstOrDefault(x => x.Padrao) ?? (g.Count() == 1 ? g.First() : null))
            .Where(x => x is not null)
            .ToDictionary(x => x!.PessoaId, x => x!);
    }
}
