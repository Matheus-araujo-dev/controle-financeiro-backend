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
///    novo resumo é exigido. O código é aleatório, guardado no servidor, de uso único
///    e não vale no turno em que foi emitido (SEG-12; ver <see cref="IRegistroConfirmacoes"/>).
/// O papel é conferido uma vez, no <see cref="ExecutorFerramentas"/> (SEG-13).
/// </summary>
public sealed class OperacaoTool(IOperacaoAgente operacao, IClock clock, IRegistroConfirmacoes confirmacoes)
    : IFinanceTool, IFerramentaComResolucaoPropria, IFerramentaComConfirmacaoPropria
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

        var impressao = CalcularImpressao(operacao.Nome, context, plano);
        var confirmacaoInformada = entrada[CampoConfirmacao]?.ToString()?.Trim();
        SituacaoConfirmacao? situacao = string.IsNullOrEmpty(confirmacaoInformada)
            ? null
            : await confirmacoes.ConsumirAsync(confirmacaoInformada, operacao.Nome, context, impressao, cancellationToken);

        if (situacao == SituacaoConfirmacao.JaUtilizada)
            return MensagensConfirmacao.JaExecutada(operacao.Nome);

        if (situacao != SituacaoConfirmacao.Confirmada)
        {
            var codigo = situacao == SituacaoConfirmacao.MesmoTurno
                ? confirmacaoInformada!
                : await confirmacoes.EmitirAsync(operacao.Nome, context, impressao, cancellationToken);
            var avisos = plano.Avisos.ToList();
            if (MensagensConfirmacao.Aviso(situacao) is { } aviso)
                avisos.Insert(0, aviso);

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

    /// <summary>
    /// Execução de um item de lote: a confirmação é a do lote inteiro (dada no executor), então aqui
    /// só planeja e executa. Plano incompleto vira recusa com o que falta.
    /// </summary>
    public async Task<string> ExecutarItemDeLoteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var entrada = AgenteJson.TentarObjeto(inputJson) ?? new JsonObject();
        var dados = new DadosOperacao(entrada, DataReferencia.Hoje(clock));
        var plano = await operacao.PlanejarAsync(dados, context, cancellationToken);
        plano.AdicionarPendencias(dados.ErrosFormato);
        if (!plano.Pronto)
        {
            return ErroFerramenta.Criar(
                CodigoErroFerramenta.Validacao,
                "Faltam dados: " + string.Join(" ", plano.Pendencias.Select(p => $"{p.Campo}: {p.Mensagem}")),
                campo: plano.Pendencias[0].Campo,
                pendencias: plano.Pendencias);
        }

        var resultado = await operacao.ExecutarAsync(plano, context, cancellationToken);
        return AgenteJson.Serializar(new { status = "concluido", sucesso = true, operacao = operacao.Nome, resultado });
    }

    /// <summary>Impressão da intenção: operação, família, usuário e dados resolvidos.</summary>
    public static string CalcularImpressao(string nomeOperacao, ToolContext contexto, PlanoOperacao plano)
    {
        var material = $"{nomeOperacao}|{contexto.FamiliaId}|{contexto.UsuarioId}|{plano.ImpressaoDigital()}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant();
    }

    public static string GerarSchema(IReadOnlyList<CampoOperacao> campos)
    {
        var propriedades = PropriedadesSchema(campos);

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

    private static JsonObject PropriedadesSchema(IReadOnlyList<CampoOperacao> campos)
    {
        var propriedades = new JsonObject();
        foreach (var campo in campos)
            propriedades[campo.Nome] = DefinicaoSchema(campo);
        return propriedades;
    }

    private static JsonObject DefinicaoSchema(CampoOperacao campo)
    {
        var (tipo, sufixo) = campo.Tipo switch
        {
            TipoCampo.Numero => ("number", string.Empty),
            TipoCampo.Inteiro => ("integer", string.Empty),
            TipoCampo.Booleano => ("boolean", string.Empty),
            TipoCampo.Data => ("string", " Formato AAAA-MM-DD (também aceita dd/MM/aaaa, 'hoje', 'ontem')."),
            TipoCampo.Referencia => ("string", " Aceita o nome (como o usuário falou) ou o ID."),
            TipoCampo.Lista => ("array", string.Empty),
            _ => ("string", string.Empty)
        };

        var definicao = new JsonObject
        {
            ["type"] = tipo,
            ["description"] = campo.Descricao + sufixo
        };

        if (campo.Valores is { Count: > 0 })
            definicao["enum"] = new JsonArray(campo.Valores.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());

        if (campo.Tipo == TipoCampo.Lista && campo.Itens is { Count: > 0 } itens)
        {
            definicao["items"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = PropriedadesSchema(itens),
                ["required"] = new JsonArray(itens.Where(c => c.Obrigatorio).Select(c => (JsonNode)JsonValue.Create(c.Nome)!).ToArray())
            };
        }

        return definicao;
    }
}
