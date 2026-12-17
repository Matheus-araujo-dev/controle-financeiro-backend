using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.SharedKernel.Abstractions;
using UglyToad.PdfPig;
using DomainCodigoPagamento = ControleFinanceiro.Domain.Financeiro.CodigoPagamento;

namespace ControleFinanceiro.Application.Financeiro.CodigosPagamento;

/// <summary>
/// Lê códigos de pagamento de um boleto/fatura em PDF (texto das páginas: linhas digitáveis e Pix
/// copia-e-cola impressos) e de textos já lidos no navegador (ex.: o conteúdo de um QR Code).
/// O QR Code em si não é decodificado aqui: o navegador renderiza a página e lê o QR.
/// </summary>
public sealed class CodigoPagamentoExtracaoService(IClock clock)
{
    public const string FonteTextoPdf = "TEXTO_PDF";
    public const string FonteInformado = "INFORMADO";
    public const int MaximoTextosInformados = 20;
    public const int MaximoPaginas = 30;

    public const long MaximoBytesPdf = 10 * 1024 * 1024;

    /// <summary>
    /// Regras de entrada da extração, iguais para a tela (API) e o MCP: um PDF (até 10 MB) e/ou textos
    /// lidos do arquivo (QR Codes decodificados). Devolve a mensagem de erro, ou null se válido.
    /// </summary>
    public static string? ValidarEntrada(string? nomeArquivo, string? contentType, long? tamanho, IReadOnlyCollection<string>? textos)
    {
        var temTexto = textos is not null && textos.Any(t => !string.IsNullOrWhiteSpace(t));
        if (nomeArquivo is null && !temTexto)
            return "Envie um PDF ou os códigos lidos do arquivo.";
        if (nomeArquivo is null) return null;
        if (tamanho > MaximoBytesPdf)
            return "O PDF deve ter no máximo 10 MB.";
        var ehPdf = string.Equals(contentType, "application/pdf", StringComparison.OrdinalIgnoreCase)
            || nomeArquivo.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        return ehPdf ? null : "Envie um arquivo PDF. Imagens são lidas no navegador.";
    }

    public CodigoPagamentoAnaliseResponse Analisar(AnalisarCodigoPagamentoRequest request) =>
        CodigoPagamentoContaHelper.Analisar(request.Codigo, DataReferencia.Hoje(clock));

    public ExtrairCodigosPagamentoResponse Extrair(Stream? pdf, IReadOnlyCollection<string>? textosInformados)
    {
        var hoje = DataReferencia.Hoje(clock);
        var candidatos = new List<CodigoPagamentoCandidatoResponse>();
        var avisos = new List<string>();

        foreach (var texto in (textosInformados ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Take(MaximoTextosInformados))
        {
            var achados = DomainCodigoPagamento.TentarAnalisar(texto, out var direto, out _)
                ? [direto!]
                : DomainCodigoPagamento.ProcurarEmTexto(texto);
            candidatos.AddRange(achados.Select(x => Candidato(x, FonteInformado, null, hoje)));
        }

        if (pdf is not null)
        {
            try
            {
                using var documento = PdfDocument.Open(pdf);
                var numero = 0;
                foreach (var pagina in documento.GetPages())
                {
                    numero++;
                    if (numero > MaximoPaginas)
                    {
                        avisos.Add($"Só as primeiras {MaximoPaginas} páginas foram lidas.");
                        break;
                    }
                    var palavras = string.Join(" ", pagina.GetWords().Select(w => w.Text));
                    var texto = pagina.Text + "\n" + palavras;
                    candidatos.AddRange(DomainCodigoPagamento.ProcurarEmTexto(texto)
                        .Select(x => Candidato(x, FonteTextoPdf, numero, hoje)));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw ControleFinanceiro.Application.Common.Validation.ValidationExceptionFactory.Create(
                    "arquivo", "Não foi possível ler o PDF. Confira se o arquivo é um PDF válido e sem senha.");
            }
        }

        var unicos = candidatos.DistinctBy(x => x.Codigo).ToArray();
        if (unicos.Length == 0)
            avisos.Add("Nenhum código de pagamento encontrado. Se o boleto é uma imagem escaneada, cole a linha digitável manualmente.");
        return new ExtrairCodigosPagamentoResponse(unicos, avisos);
    }

    private static CodigoPagamentoCandidatoResponse Candidato(DomainCodigoPagamento codigo, string fonte, int? pagina, DateOnly hoje) =>
        new(
            codigo.Valor,
            CodigoPagamentoContaHelper.TipoContrato(codigo.Tipo),
            DomainCodigoPagamento.DescreverTipo(codigo.Tipo),
            codigo.ObterValor(),
            codigo.ObterVencimento(hoje),
            codigo.ObterNomeRecebedor(),
            fonte,
            pagina);
}
