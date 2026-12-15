using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Financeiro;

/// <summary>
/// Cota de uma pessoa numa conta única dividida (modo <c>ContaUnica</c>): a conta continua sendo uma
/// só (com o responsável principal em PagadorId/RecebedorId), e cada participante tem o seu valor e
/// percentual gravados. A soma das cotas fecha o valor líquido da conta.
/// </summary>
public sealed class ParticipanteConta : TenantEntity
{
    private ParticipanteConta()
    {
    }

    public TipoLancamentoRateio TipoLancamento { get; private set; }

    public Guid? ContaPagarId { get; private set; }

    public Guid? ContaReceberId { get; private set; }

    public Guid PessoaId { get; private set; }

    public decimal Valor { get; private set; }

    public decimal Percentual { get; private set; }

    public static ParticipanteConta CriarContaPagar(Guid contaPagarId, CotaParticipante cota, decimal valorConta) =>
        Criar(TipoLancamentoRateio.ContaPagar, contaPagarId, null, cota, valorConta);

    public static ParticipanteConta CriarContaReceber(Guid contaReceberId, CotaParticipante cota, decimal valorConta) =>
        Criar(TipoLancamentoRateio.ContaReceber, null, contaReceberId, cota, valorConta);

    /// <summary>Novo valor da cota quando o valor da conta muda (o percentual vem da nova proporção).</summary>
    public void AjustarValor(decimal valor, decimal valorConta)
    {
        Valor = valor;
        Percentual = CotasParticipantes.Percentual(valor, valorConta, Percentual);
    }

    private static ParticipanteConta Criar(
        TipoLancamentoRateio tipo, Guid? contaPagarId, Guid? contaReceberId, CotaParticipante cota, decimal valorConta)
    {
        if (cota.PessoaId == Guid.Empty)
            throw new ArgumentException("Participante é obrigatório.", nameof(cota));

        return new ParticipanteConta
        {
            TipoLancamento = tipo,
            ContaPagarId = contaPagarId,
            ContaReceberId = contaReceberId,
            PessoaId = cota.PessoaId,
            Valor = cota.Valor,
            Percentual = CotasParticipantes.Percentual(cota.Valor, valorConta, cota.PercentualReferencia)
        };
    }
}

/// <summary>Cota de uma pessoa (valor com o mesmo sinal da conta).</summary>
public sealed record CotaParticipante(Guid PessoaId, decimal Valor, decimal? PercentualReferencia = null);

/// <summary>Regras de divisão de uma conta única entre participantes.</summary>
public static class CotasParticipantes
{
    /// <summary>
    /// Valida e monta as cotas do total: 2+ pessoas distintas, o principal entre elas, e valores que
    /// fecham o total com o mesmo sinal. Sem valores, divide igualmente com os centavos no primeiro.
    /// </summary>
    public static IReadOnlyList<CotaParticipante> Definir(
        IReadOnlyList<Guid> pessoas, IReadOnlyList<decimal>? valores, decimal valorTotal, Guid? principalId = null)
    {
        if (pessoas.Count < 2)
            throw new ArgumentException("Informe ao menos duas pessoas para dividir a conta.", nameof(pessoas));
        if (pessoas.Any(x => x == Guid.Empty))
            throw new ArgumentException("Participante inválido na divisão.", nameof(pessoas));
        if (pessoas.Distinct().Count() != pessoas.Count)
            throw new ArgumentException("A mesma pessoa aparece mais de uma vez na divisão.", nameof(pessoas));
        if (principalId.HasValue && !pessoas.Contains(principalId.Value))
            throw new ArgumentException("O responsável principal precisa estar entre os participantes.", nameof(principalId));
        if (valorTotal == 0)
            throw new ArgumentException("Conta com valor zero não pode ser dividida.", nameof(valorTotal));

        if (valores is null)
        {
            var iguais = DividirIgualmente(valorTotal, pessoas.Count);
            return pessoas.Select((p, i) => new CotaParticipante(p, iguais[i])).ToArray();
        }

        if (valores.Count != pessoas.Count)
            throw new ArgumentException("Informe um valor para cada participante.", nameof(valores));
        if (valores.Any(x => x == 0 || Math.Sign(x) != Math.Sign(valorTotal)))
            throw new ArgumentException("Cada cota deve ser diferente de zero e ter o mesmo sinal do total.", nameof(valores));
        if (valores.Any(x => decimal.Round(x, 2) != x))
            throw new ArgumentException("As cotas devem ter no máximo duas casas decimais.", nameof(valores));
        if (valores.Sum() != valorTotal)
            throw new ArgumentException("A soma das cotas deve fechar o valor líquido da conta.", nameof(valores));

        return pessoas.Select((p, i) => new CotaParticipante(p, valores[i])).ToArray();
    }

    /// <summary>Divide em partes iguais em centavos; o resto fica no primeiro participante.</summary>
    public static decimal[] DividirIgualmente(decimal valorTotal, int quantidade)
    {
        if (quantidade < 1)
            throw new ArgumentException("Quantidade deve ser maior que zero.", nameof(quantidade));
        var totalCentavos = decimal.ToInt64(decimal.Round(valorTotal * 100m, 0, MidpointRounding.AwayFromZero));
        var baseCentavos = totalCentavos / quantidade;
        var resto = totalCentavos - (baseCentavos * quantidade);
        var valores = new decimal[quantidade];
        for (var i = 0; i < quantidade; i++)
            valores[i] = (baseCentavos + (i == 0 ? resto : 0)) / 100m;
        return valores;
    }

    /// <summary>
    /// Cotas de uma parte (parcela, novo valor da conta ou ocorrência) proporcionais às cotas de
    /// referência; o arredondamento fecha no primeiro participante, para a soma bater com a parte.
    /// </summary>
    public static IReadOnlyList<CotaParticipante> Proporcionais(
        IReadOnlyList<CotaParticipante> referencia, decimal valorReferencia, decimal valorParte)
    {
        if (referencia.Count == 0) return [];

        var valores = new decimal[referencia.Count];
        for (var i = 1; i < referencia.Count; i++)
        {
            var proporcao = valorReferencia != 0
                ? referencia[i].Valor / valorReferencia
                : (referencia[i].PercentualReferencia ?? 0m) / 100m;
            valores[i] = CalculoFinanceiro.Arredondar(valorParte * proporcao);
        }

        valores[0] = valorParte - valores.Skip(1).Sum();
        return referencia.Select((c, i) => new CotaParticipante(c.PessoaId, valores[i], c.PercentualReferencia)).ToArray();
    }

    /// <summary>Percentual da cota (4 casas); conta zerada mantém o percentual anterior.</summary>
    public static decimal Percentual(decimal valor, decimal valorConta, decimal? percentualAnterior = null) =>
        valorConta == 0
            ? percentualAnterior ?? 0m
            : decimal.Round(valor / valorConta * 100m, 4, MidpointRounding.AwayFromZero);
}
