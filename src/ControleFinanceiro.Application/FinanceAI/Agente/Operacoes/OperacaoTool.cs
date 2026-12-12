using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Expõe uma <see cref="IOperacaoAgente"/> como ferramenta com protocolo em duas
/// etapas garantido por código (e não só pelo prompt):
/// 1) sem "confirmacao" → devolve "incompleto" (o que falta + opções) ou
///    "aguardando_confirmacao" (resumo + código);
/// 2) com o código correto → executa. Se os dados mudarem, o código muda e um
///    novo resumo é exigido.
/// </summary>
public sealed class OperacaoTool(IOperacaoAgente operacao, IClock clock) : IFinanceTool, IFerramentaComResolucaoPropria, IFerramentaComConfirmacaoPropria
{
    public const string CampoConfirmacao = "confirmacao";

    private const string Protocolo =
        " Envie somente o que o usuário disse (nomes servem; IDs não são necessários) e OMITA o que ele não informou — " +
        "a ferramenta completa com padrões do cadastro/histórico ou devolve status \"incompleto\" com as perguntas e opções. " +
        "Com tudo resolvido, devolve \"aguardando_confirmacao\" com um resumo e o código em \"confirmacao\": mostre o resumo, " +
        "peça um \"sim\" explícito e só então chame de novo com os MESMOS dados e o código.";

    private string? _schema;

    public IOperacaoAgente Operacao => operacao;

    public string Name => operacao.Nome;

    public string Description => operacao.Descricao + Protocolo;

    public string InputSchema => _schema ??= GerarSchema(operacao.Campos);

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        if (context.Papel == PapelFamilia.Visualizador)
        {
            return ErroFerramenta.Criar(
                CodigoErroFerramenta.Permissao,
                "Visualizadores não podem alterar dados financeiros.",
                proximoPasso: "Informe ao usuário que o papel dele permite apenas consultas.");
        }

        var entrada = AgenteJson.TentarObjeto(inputJson) ?? new JsonObject();
        var dados = new DadosOperacao(entrada, DataReferencia.Hoje(clock));
        var plano = await operacao.PlanejarAsync(dados, context, cancellationToken);
        plano.AdicionarPendencias(dados.ErrosFormato);

        var preenchido = plano.Valores
            .Select(v => new { campo = v.Campo, rotulo = v.Rotulo, valor = v.Exibicao, origem = PlanoOperacao.DescreverOrigem(v.Origem) })
            .ToList();

        if (!plano.Pronto)
        {
            return AgenteJson.Serializar(new
            {
                status = "incompleto",
                operacao = operacao.Nome,
                faltando = plano.Pendencias,
                preenchido,
                avisos = plano.Avisos.Count > 0 ? plano.Avisos : null,
                proximoPasso = "Pergunte ao usuário SOMENTE o que está em \"faltando\" (ofereça as opções, se houver), " +
                    "em uma única mensagem curta. Depois chame esta ferramenta de novo com todos os dados."
            });
        }

        var codigo = CalcularCodigo(operacao.Nome, context, plano);
        var confirmacaoInformada = entrada[CampoConfirmacao]?.ToString()?.Trim();

        if (!string.Equals(confirmacaoInformada, codigo, StringComparison.OrdinalIgnoreCase))
        {
            var avisos = plano.Avisos.ToList();
            if (!string.IsNullOrEmpty(confirmacaoInformada))
                avisos.Insert(0, "Os dados mudaram desde o último resumo (ou o código não confere): confirme este novo resumo com o usuário.");

            return AgenteJson.Serializar(new
            {
                status = "aguardando_confirmacao",
                operacao = operacao.Nome,
                titulo = operacao.Titulo,
                resumo = plano.Resumo(),
                preenchido,
                avisos = avisos.Count > 0 ? avisos : null,
                confirmacao = codigo,
                proximoPasso = "Mostre o resumo ao usuário e pergunte se pode confirmar. Somente após um \"sim\" explícito, " +
                    $"chame {operacao.Nome} de novo com os mesmos dados e \"confirmacao\": \"{codigo}\". " +
                    "Se o usuário alterar algo, chame sem o código para gerar um novo resumo."
            });
        }

        var resultado = await operacao.ExecutarAsync(plano, context, cancellationToken);
        return AgenteJson.Serializar(new
        {
            status = "concluido",
            sucesso = true,
            operacao = operacao.Nome,
            resultado
        });
    }

    public static string CalcularCodigo(string nomeOperacao, ToolContext contexto, PlanoOperacao plano)
    {
        var material = $"{nomeOperacao}|{contexto.FamiliaId}|{contexto.UsuarioId}|{plano.ImpressaoDigital()}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return "cf-" + Convert.ToHexString(hash, 0, 5).ToLowerInvariant();
    }

    public static string GerarSchema(IReadOnlyList<CampoOperacao> campos)
    {
        var propriedades = new JsonObject();
        foreach (var campo in campos)
        {
            var (tipo, sufixo) = campo.Tipo switch
            {
                TipoCampo.Numero => ("number", string.Empty),
                TipoCampo.Inteiro => ("integer", string.Empty),
                TipoCampo.Booleano => ("boolean", string.Empty),
                TipoCampo.Data => ("string", " Formato AAAA-MM-DD (também aceita dd/MM/aaaa, 'hoje', 'ontem')."),
                TipoCampo.Referencia => ("string", " Aceita o nome (como o usuário falou) ou o ID."),
                _ => ("string", string.Empty)
            };

            var definicao = new JsonObject
            {
                ["type"] = tipo,
                ["description"] = campo.Descricao + sufixo
            };

            if (campo.Valores is { Count: > 0 })
                definicao["enum"] = new JsonArray(campo.Valores.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());

            propriedades[campo.Nome] = definicao;
        }

        propriedades[CampoConfirmacao] = new JsonObject
        {
            ["type"] = "string",
            ["description"] = "Código devolvido em \"aguardando_confirmacao\". Envie SOMENTE depois que o usuário confirmar explicitamente o resumo."
        };

        var obrigatorios = new JsonArray(campos.Where(c => c.Obrigatorio).Select(c => (JsonNode)JsonValue.Create(c.Nome)!).ToArray());

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = propriedades,
            ["required"] = obrigatorios
        }.ToJsonString(AgenteJson.Opcoes);
    }
}
