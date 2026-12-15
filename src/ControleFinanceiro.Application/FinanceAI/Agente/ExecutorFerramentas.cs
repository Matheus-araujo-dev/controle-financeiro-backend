using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Domain.Identidade;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Ferramentas que resolvem as próprias referências por nome (com regras mais
/// ricas, ex.: cadastrar o fornecedor novo) e não passam pela resolução genérica.
/// </summary>
public interface IFerramentaComResolucaoPropria;

public sealed record ResultadoFerramenta(string Saida, bool Sucesso);

public interface IExecutorFerramentas
{
    Task<ResultadoFerramenta> ExecutarAsync(
        IFinanceTool ferramenta,
        string? entradaJson,
        ToolContext contexto,
        CancellationToken cancellationToken);
}

/// <summary>
/// Pipeline único de execução de ferramentas, usado pelo chat, pelo WhatsApp e
/// pelo servidor MCP: valida a entrada, troca nomes por IDs, executa e converte
/// exceções de regra de negócio em erros estruturados que dizem à LLM o que fazer.
/// </summary>
public sealed class ExecutorFerramentas(
    IAppDbContext db,
    ResolvedorArgumentos resolvedorArgumentos,
    IRegistroConfirmacoes confirmacoes,
    ISimulacaoEscrita simulacao,
    ILogger<ExecutorFerramentas> logger) : IExecutorFerramentas
{
    public async Task<ResultadoFerramenta> ExecutarAsync(
        IFinanceTool ferramenta,
        string? entradaJson,
        ToolContext contexto,
        CancellationToken cancellationToken)
    {
        // Mesma regra do PapelEscritaFilter da API REST, aplicada no despacho
        // (chat, WhatsApp e MCP) em vez de depender de cada ferramenta.
        if (contexto.Papel == PapelFamilia.Visualizador && !FerramentasSomenteLeitura.Contem(ferramenta.Name))
        {
            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.Permissao,
                "Seu acesso a esta família é somente leitura.",
                proximoPasso: "Informe ao usuário que o papel dele permite apenas consultas."));
        }

        // Decisão do Matheus: chave de API de escrita gerencia contas gerenciais
        // (categorias) sem papel de administrador. A exceção é só para
        // gerenciar_categoria e só com escopo de escrita; membro logado pela
        // tela/chat continua precisando ser administrador, e chave de leitura
        // ou worker já cai na regra de Visualizador acima.
        var chaveEscritaGerenciaCategoria = ferramenta.Name == "gerenciar_categoria"
            && EscopoApiKey.PermiteEscrita(contexto.EscopoApiKey);
        if (contexto.Papel != PapelFamilia.Administrador
            && FerramentasApenasAdministrador.Contem(ferramenta.Name)
            && !chaveEscritaGerenciaCategoria)
        {
            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.Permissao,
                "Apenas administradores da família podem executar esta ação.",
                proximoPasso: "Informe ao usuário que esta ação exige o papel Administrador e que ele pode pedir a um administrador da família."));
        }

        JsonObject entrada;
        try
        {
            var no = string.IsNullOrWhiteSpace(entradaJson) ? new JsonObject() : JsonNode.Parse(entradaJson);
            if (no is not JsonObject obj)
                return Falha(ErroFerramenta.Criar(
                    CodigoErroFerramenta.EntradaInvalida,
                    "Os argumentos da ferramenta devem ser um objeto JSON.",
                    proximoPasso: "Chame a ferramenta novamente com um objeto JSON conforme o schema."));
            entrada = obj;
        }

        catch (JsonException)
        {
            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.EntradaInvalida,
                "Os argumentos da ferramenta não são um JSON válido.",
                proximoPasso: "Chame a ferramenta novamente com um objeto JSON válido conforme o schema."));
        }

        // Campo fora do schema (typo incluído) é recusado, não ignorado em silêncio —
        // antes de resolver nomes, confirmar ou executar qualquer coisa.
        if (ValidadorEsquemaFerramenta.Validar(ferramenta, entrada) is { } erroEsquema)
            return Falha(erroEsquema);

        // Escritas sem protocolo próprio passam pelo protocolo de confirmação (SEG-06):
        // o código nunca chega à ferramenta e é calculado sobre os argumentos como vieram.
        var exigeConfirmacao = ConfirmacaoEscrita.Exige(ferramenta);
        var codigoInformado = exigeConfirmacao ? ConfirmacaoEscrita.ExtrairCodigo(entrada) : null;
        var argumentosOriginais = exigeConfirmacao ? (JsonObject)entrada.DeepClone() : null;

        IReadOnlyList<ReferenciaResolvidaInfo> resolvidas = [];
        if (ferramenta is not IFerramentaComResolucaoPropria)
        {
            var resolucao = await resolvedorArgumentos.ResolverAsync(entrada, cancellationToken);
            if (resolucao.Pendencias.Count > 0)
            {
                return Falha(ErroFerramenta.Criar(
                    resolucao.Ambiguo ? CodigoErroFerramenta.ReferenciaAmbigua : CodigoErroFerramenta.ReferenciaNaoEncontrada,
                    resolucao.Pendencias[0].Mensagem,
                    campo: resolucao.Pendencias[0].Campo,
                    opcoes: resolucao.Pendencias[0].Opcoes,
                    pendencias: resolucao.Pendencias,
                    proximoPasso: "Pergunte ao usuário qual opção ele quer (mostre as opções) e chame a ferramenta de novo com o nome exato ou o ID."));
            }

            resolvidas = resolucao.Resolvidas;
        }

        if (exigeConfirmacao)
        {
            var impressao = ConfirmacaoEscrita.CalcularImpressao(ferramenta.Name, contexto, argumentosOriginais!);
            SituacaoConfirmacao? situacao = codigoInformado is null
                ? null
                : await confirmacoes.ConsumirAsync(codigoInformado, ferramenta.Name, contexto, impressao, cancellationToken);

            if (situacao == SituacaoConfirmacao.JaUtilizada)
                return new ResultadoFerramenta(MensagensConfirmacao.JaExecutada(ferramenta.Name), false);

            if (situacao != SituacaoConfirmacao.Confirmada)
            {
                // Validar antes de pedir confirmação: simula a escrita inteira com
                // rollback (mesmas regras/bloqueios do AppService da tela). Operação
                // inválida é recusada aqui, sem código — nunca se confirma um resumo
                // que ainda vai falhar. No mesmo turno o código já foi validado ao emitir.
                if (situacao != SituacaoConfirmacao.MesmoTurno
                    && ferramenta is IFerramentaComSimulacaoPrevia
                    && await ValidarSimulandoAsync(ferramenta, entrada, contexto, cancellationToken) is { } invalida)
                {
                    return invalida;
                }

                // No mesmo turno o código continua o mesmo: só falta o "sim" do usuário.
                var codigo = situacao == SituacaoConfirmacao.MesmoTurno
                    ? codigoInformado!
                    : await confirmacoes.EmitirAsync(ferramenta.Name, contexto, impressao, cancellationToken);
                return new ResultadoFerramenta(
                    ConfirmacaoEscrita.AguardandoConfirmacao(ferramenta, argumentosOriginais!, codigo, MensagensConfirmacao.Aviso(situacao), resolvidas),
                    true);
            }
        }

        return await ExecutarComErrosEstruturadosAsync(
            ferramenta,
            () => ferramenta.ExecuteAsync(entrada.ToJsonString(), contexto, cancellationToken),
            resolvidas,
            cancellationToken);
    }

    /// <summary>
    /// Roda a escrita em simulação (rollback) só para validar: devolve o erro estruturado
    /// quando a operação é inválida, ou null quando ela passaria na execução de verdade.
    /// </summary>
    private async Task<ResultadoFerramenta?> ValidarSimulandoAsync(
        IFinanceTool ferramenta,
        JsonObject entrada,
        ToolContext contexto,
        CancellationToken cancellationToken)
    {
        var resultado = await ExecutarComErrosEstruturadosAsync(
            ferramenta,
            () => simulacao.ExecutarSemGravarAsync(
                () => ferramenta.ExecuteAsync(entrada.ToJsonString(), contexto, cancellationToken),
                cancellationToken),
            resolvidas: [],
            cancellationToken);
        return resultado.Sucesso ? null : resultado;
    }

    private async Task<ResultadoFerramenta> ExecutarComErrosEstruturadosAsync(
        IFinanceTool ferramenta,
        Func<Task<string>> executar,
        IReadOnlyList<ReferenciaResolvidaInfo> resolvidas,
        CancellationToken cancellationToken)
    {
        try
        {
            var saida = await executar();
            saida = AnexarResolucoes(saida, resolvidas);
            if (FerramentasConteudoExterno.Contem(ferramenta.Name))
                saida = FerramentasConteudoExterno.Marcar(saida);
            var sucesso = !AgenteJson.IndicaFalha(saida);
            return new ResultadoFerramenta(LimitarSaida(saida, ferramenta.Name), sucesso);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (LlmUnavailableException)
        {
            throw;
        }
        catch (ApplicationValidationException ex)
        {
            var pendencias = ex.Errors
                .Select(e => new PendenciaCampo(e.Key, string.Join(" ", e.Value)))
                .ToList();
            var primeira = pendencias.FirstOrDefault();

            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.Validacao,
                primeira is null ? ex.Message : $"{primeira.Campo}: {primeira.Mensagem}",
                campo: primeira?.Campo,
                pendencias: pendencias,
                proximoPasso: "Explique a regra ao usuário, pergunte o dado correto e tente de novo. Não invente valores."));
        }
        catch (FaturaIndisponivelException ex)
        {
            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.FaturaIndisponivel,
                ex.Message,
                campo: "forcarProximaFatura",
                opcoes: [new OpcaoSugerida("true", "Lançar na próxima fatura em aberto"), new OpcaoSugerida("false", "Não lançar")],
                proximoPasso: "Pergunte ao usuário se deseja lançar na próxima fatura; se sim, repita com forcarProximaFatura=true."));
        }
        catch (ForbiddenException ex)
        {
            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.Permissao,
                ex.Message,
                proximoPasso: "Informe ao usuário que ele não tem permissão para esta ação."));
        }
        catch (KeyNotFoundException ex)
        {
            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.ReferenciaNaoEncontrada,
                ex.Message,
                proximoPasso: "Confira o registro com o usuário (use carregar_contexto ou a busca correspondente) e tente de novo."));
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException)
        {
            // CC-01: argumento num formato que a ferramenta não aceita — é erro de entrada, não de regra.
            logger.LogInformation(ex, "Argumento em formato inválido para a ferramenta {Ferramenta}", ferramenta.Name);
            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.EntradaInvalida,
                "Algum argumento veio em formato inválido para esta ferramenta.",
                proximoPasso: "Releia o schema da ferramenta e chame de novo com os tipos corretos (números como número, datas YYYY-MM-DD, IDs como texto)."));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            logger.LogInformation(ex, "Regra de negócio violada pela ferramenta {Ferramenta}", ferramenta.Name);
            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.RegraNegocio,
                ex.Message,
                proximoPasso: "Explique a regra ao usuário e ajuste os dados com ele antes de tentar de novo."));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Erro inesperado ao executar a ferramenta {Ferramenta}", ferramenta.Name);
            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.ErroInterno,
                "Erro inesperado ao executar a ferramenta.",
                proximoPasso: "Informe ao usuário que houve uma falha técnica; não repita a mesma chamada mais de uma vez."));
        }
        finally
        {
            // Ferramentas persistem o próprio trabalho. Entidades rastreadas por uma
            // execução que falhou não podem vazar para o SaveChanges seguinte
            // (ex.: o que grava a conversa).
            db.LimparChangeTracker();
        }
    }

    /// <summary>
    /// Teto da saída de uma ferramenta (PERF-03): o resultado entra inteiro no contexto da rodada e é gravado em
    /// <c>AiToolCall</c>. Acima disso a saída vira um objeto com o trecho inicial e o aviso para filtrar.
    /// </summary>
    public const int MaximoCaracteresSaida = 12_000;

    private static string LimitarSaida(string saida, string ferramenta)
    {
        if (saida.Length <= MaximoCaracteresSaida)
            return saida;

        // O trecho vai como string JSON (aspas escapadas); reduz até o envelope inteiro caber no teto.
        var tamanhoTrecho = MaximoCaracteresSaida;
        string envelope;
        do
        {
            tamanhoTrecho = tamanhoTrecho * 3 / 4;
            envelope = new JsonObject
            {
                ["sucesso"] = true,
                ["truncado"] = true,
                ["aviso"] = $"O resultado de {ferramenta} tinha {saida.Length} caracteres e só o início foi mantido. "
                    + "Use filtros (nome, período, status, conta) ou paginação para ver o restante; não conclua totais a partir deste trecho.",
                ["parcial"] = saida[..tamanhoTrecho]
            }.ToJsonString(OpcoesEnvelope);
        }
        while (envelope.Length > MaximoCaracteresSaida && tamanhoTrecho > 100);

        return envelope;
    }

    private static readonly JsonSerializerOptions OpcoesEnvelope = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static ResultadoFerramenta Falha(string saida) => new(saida, false);

    private static string AnexarResolucoes(string saida, IReadOnlyList<ReferenciaResolvidaInfo> resolvidas)
    {
        if (resolvidas.Count == 0)
            return saida;

        var obj = AgenteJson.TentarObjeto(saida);
        if (obj is null)
            return saida;

        obj["referenciasResolvidas"] = JsonSerializer.SerializeToNode(resolvidas, AgenteJson.Opcoes);
        return obj.ToJsonString(AgenteJson.Opcoes);
    }
}
