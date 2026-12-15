using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Campo "codigoPagamento" das operações de conta a pagar: valida e normaliza com as mesmas
/// regras da tela (Pix copia-e-cola com CRC, chave Pix, linha digitável/código de barras).
/// </summary>
internal static class CodigoPagamentoOperacao
{
    public const string Campo = "codigoPagamento";

    public const string DescricaoCampo =
        "Código para pagar a conta: Pix copia e cola, chave Pix (CPF, CNPJ, e-mail, telefone ou aleatória) ou linha digitável/código de barras do boleto. O tipo é detectado. Na alteração, null ou \"\" remove o código.";

    /// <summary>
    /// Na criação: código normalizado ou nulo. Na alteração (<paramref name="permiteRemover"/>):
    /// nulo = campo ausente (mantém), "" = remover, senão o código normalizado.
    /// </summary>
    public static string? Planejar(PlanoOperacao plano, DadosOperacao dados, bool permiteRemover = false)
    {
        var texto = dados.Texto(Campo);
        if (texto is null)
        {
            if (permiteRemover && dados.Presente(Campo))
            {
                plano.Definir(Campo, "Código de pagamento", "(remover)", string.Empty, OrigemValor.Informado);
                return string.Empty;
            }
            return null;
        }

        if (!CodigoPagamento.TentarAnalisar(texto, out var codigo, out var erro))
        {
            plano.Pendente(Campo, erro!);
            return null;
        }

        plano.Definir(Campo, "Código de pagamento",
            $"{CodigoPagamento.DescreverTipo(codigo!.Tipo)}: {Resumir(codigo.Valor)}", codigo.Valor, OrigemValor.Informado);
        return codigo.Valor;
    }

    public static object? Descrever(CodigoPagamentoResponse? pagamento) =>
        pagamento?.CodigoEfetivo is null
            ? null
            : new
            {
                codigo = pagamento.Codigo,
                tipo = pagamento.TipoDescricao,
                codigoEfetivo = pagamento.CodigoEfetivo,
                tipoEfetivo = pagamento.TipoEfetivoDescricao,
                origem = pagamento.OrigemEfetivo == "PESSOA" ? "chave Pix padrão do recebedor" : "conta"
            };

    private static string Resumir(string valor) => valor.Length <= 60 ? valor : valor[..28] + "…" + valor[^28..];

    public const string CampoCompetencias = "codigosPorCompetencia";

    public static CampoOperacao CampoCodigosPorCompetencia { get; } = new(
        CampoCompetencias, TipoCampo.Lista,
        "Só com recorrente=true: códigos de pagamento (Pix/boleto) de meses seguintes, lista de {competencia: 'aaaa-mm', codigo}. Cada ocorrência gerada nasce com o código do seu mês.",
        Itens:
        [
            new("competencia", TipoCampo.Texto, "Mês da ocorrência (aaaa-mm).", Obrigatorio: true),
            new("codigo", TipoCampo.Texto, "Pix copia e cola, chave Pix ou linha digitável.", Obrigatorio: true)
        ]);

    /// <summary>Lê e valida os códigos por competência; nulo quando o campo não veio ou há pendência.</summary>
    public static IReadOnlyList<CodigoPagamentoCompetenciaRequest>? PlanejarCompetencias(
        PlanoOperacao plano, DadosOperacao dados, bool recorrente)
    {
        var itens = dados.Itens(CampoCompetencias);
        if (itens.Count == 0) return null;
        if (!recorrente)
        {
            plano.Pendente(CampoCompetencias, "Códigos por competência só valem para lançamento recorrente (recorrente=true).");
            return null;
        }
        var resultado = new List<CodigoPagamentoCompetenciaRequest>();
        foreach (var item in itens)
        {
            var competencia = item.Texto("competencia");
            if (competencia is null
                || !DateOnly.TryParseExact(competencia + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out _))
            {
                plano.Pendente(CampoCompetencias, $"Competência '{competencia}' inválida: use aaaa-mm.");
                return null;
            }
            if (!CodigoPagamento.TentarAnalisar(item.Texto("codigo"), out var codigo, out var erro))
            {
                plano.Pendente(CampoCompetencias, $"{competencia}: {erro}");
                return null;
            }
            resultado.Add(new CodigoPagamentoCompetenciaRequest(competencia, codigo!.Valor));
        }
        plano.Definir(CampoCompetencias, "Códigos por competência",
            string.Join("; ", resultado.Select(x => $"{x.Competencia}: {Resumir(x.Codigo!)}")),
            string.Join("|", resultado.Select(x => $"{x.Competencia}={x.Codigo}")), OrigemValor.Informado);
        return resultado;
    }
}
