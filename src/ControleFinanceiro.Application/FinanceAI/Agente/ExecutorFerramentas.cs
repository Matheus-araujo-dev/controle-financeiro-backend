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
    ILogger<ExecutorFerramentas> logger,
    Common.Lote.ExecutorLote? executorLote = null,
    IOperacaoCorrente? operacaoCorrente = null) : IExecutorFerramentas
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
            && FerramentasApenasAdministrador.ExigeAdministrador(ferramenta.Name, EntradaParaPapel(ferramenta.Name, entradaJson))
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

        if (FerramentasComLote.Contem(ferramenta.Name) && entrada.ContainsKey(FerramentasComLote.CampoItens) && executorLote is not null)
            return await ExecutarLoteAsync(ferramenta, entrada, contexto, executorLote, cancellationToken);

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
                string? previa = null;
                if (situacao != SituacaoConfirmacao.MesmoTurno && ferramenta is IFerramentaComSimulacaoPrevia)
                {
                    var simulado = await ValidarSimulandoAsync(ferramenta, entrada, contexto, cancellationToken);
                    if (!simulado.Sucesso)
                        return simulado;
                    previa = ConfirmacaoEscrita.ExtrairPrevia(simulado.Saida);
                }

                // No mesmo turno o código continua o mesmo: só falta o "sim" do usuário.
                var codigo = situacao == SituacaoConfirmacao.MesmoTurno
                    ? codigoInformado!
                    : await confirmacoes.EmitirAsync(ferramenta.Name, contexto, impressao, cancellationToken);
                return new ResultadoFerramenta(
                    ConfirmacaoEscrita.AguardandoConfirmacao(ferramenta, argumentosOriginais!, codigo, MensagensConfirmacao.Aviso(situacao), resolvidas, previa),
                    true);
            }
        }

        // Escrita: tudo o que ela gravar fica numa operação desfazível (desfazer_operacao).
        var escrita = !FerramentasSomenteLeitura.Contem(ferramenta.Name) && operacaoCorrente is not null;
        if (escrita)
            operacaoCorrente!.Iniciar();
        try
        {
            var resultado = await ExecutarComErrosEstruturadosAsync(
                ferramenta,
                () => ferramenta.ExecuteAsync(entrada.ToJsonString(), contexto, cancellationToken),
                resolvidas,
                cancellationToken);
            return escrita && operacaoCorrente!.Registrou && resultado.Sucesso
                ? resultado with { Saida = AnexarOperacao(resultado.Saida, operacaoCorrente.Id!.Value) }
                : resultado;
        }
        finally
        {
            if (escrita)
                operacaoCorrente!.Encerrar();
        }
    }

    /// <summary>
    /// Só lê a entrada (sem validar) quando a ferramenta [admin] tem ações liberadas ao membro;
    /// JSON inválido conta como "sem ação" e exige administrador.
    /// </summary>
    private static JsonObject? EntradaParaPapel(string nome, string? entradaJson)
    {
        if (!FerramentasApenasAdministrador.AcoesLiberadasAoMembro.ContainsKey(nome) || string.IsNullOrWhiteSpace(entradaJson))
            return null;
        try
        {
            return JsonNode.Parse(entradaJson) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string AnexarOperacao(string saida, Guid operacaoId)
    {
        var obj = AgenteJson.TentarObjeto(saida);
        if (obj is null)
            return saida;
        obj["operacaoId"] = operacaoId.ToString();
        obj["desfazer"] = "Para desfazer esta escrita (até 60 segundos), chame desfazer_operacao com este operacaoId.";
        return obj.ToJsonString(AgenteJson.Opcoes);
    }

    /// <summary>
    /// Lote numa ferramenta de escrita: valida cada item pelo schema da chamada individual, simula
    /// todos (savepoint por item, nada gravado) e emite UM código para o lote inteiro; com o código,
    /// executa os itens que passaram na prévia e devolve o relatório por item e o operacaoId.
    /// </summary>
    private async Task<ResultadoFerramenta> ExecutarLoteAsync(
        IFinanceTool ferramenta,
        JsonObject entrada,
        ToolContext contexto,
        Common.Lote.ExecutorLote lote,
        CancellationToken cancellationToken)
    {
        var codigoInformado = ConfirmacaoEscrita.ExtrairCodigo(entrada);
        var argumentosOriginais = (JsonObject)entrada.DeepClone();
        var extras = entrada.Select(p => p.Key)
            .Where(k => k is not (FerramentasComLote.CampoItens or FerramentasComLote.CampoAtomico))
            .ToList();
        if (extras.Count > 0)
            return Falha(ErroFerramenta.Criar(CodigoErroFerramenta.EntradaInvalida,
                $"Com \"itens\", os campos de item vão dentro de cada item (fora do lote: {string.Join(", ", extras)}).",
                campo: extras[0],
                proximoPasso: "Mova esses campos para dentro de cada item de \"itens\" e chame de novo."));

        if (entrada[FerramentasComLote.CampoItens] is not JsonArray lista)
            return Falha(ErroFerramenta.Criar(CodigoErroFerramenta.EntradaInvalida, "\"itens\" deve ser uma lista de objetos.",
                campo: FerramentasComLote.CampoItens));
        var atomico = entrada[FerramentasComLote.CampoAtomico] is JsonValue v && v.TryGetValue<bool>(out var a) && a;

        var itens = new List<JsonObject>(lista.Count);
        for (var i = 0; i < lista.Count; i++)
        {
            if (lista[i] is not JsonObject item)
                return Falha(ErroFerramenta.Criar(CodigoErroFerramenta.EntradaInvalida, $"itens[{i}] deve ser um objeto.", campo: $"itens[{i}]"));
            if (ValidadorEsquemaFerramenta.Validar(ferramenta, item) is { } erroItem)
                return Falha(erroItem);
            itens.Add(item);
        }

        try
        {
            Common.Lote.ExecutorLote.ValidarQuantidade(itens.Count);
        }
        catch (ApplicationValidationException ex)
        {
            return Falha(ErroFerramenta.Criar(CodigoErroFerramenta.Validacao, ex.Errors.SelectMany(e => e.Value).First(), campo: FerramentasComLote.CampoItens));
        }

        var impressao = ConfirmacaoEscrita.CalcularImpressao(ferramenta.Name, contexto, argumentosOriginais);
        SituacaoConfirmacao? situacao = codigoInformado is null
            ? null
            : await confirmacoes.ConsumirAsync(codigoInformado, ferramenta.Name, contexto, impressao, cancellationToken);
        if (situacao == SituacaoConfirmacao.JaUtilizada)
            return new ResultadoFerramenta(MensagensConfirmacao.JaExecutada(ferramenta.Name), false);

        Func<JsonObject, CancellationToken, Task<Common.Lote.ResultadoItem>> executarItem =
            (item, ct) => ExecutarItemDeLoteAsync(ferramenta, item, contexto, ct);

        if (situacao != SituacaoConfirmacao.Confirmada)
        {
            var previa = await lote.SimularAsync(itens, executarItem, atomico, cancellationToken);
            var resumo = Relatorio(previa);
            if (previa.Ok == 0 || (atomico && previa.Recusados + previa.Erros > 0))
            {
                return Falha(AgenteJson.Serializar(new
                {
                    sucesso = false,
                    codigo = CodigoErroFerramenta.Validacao,
                    erro = previa.Ok == 0
                        ? "Todos os itens do lote seriam recusados; nada a confirmar."
                        : "Lote atômico com item recusado: nada seria gravado.",
                    resumo = resumo.Resumo,
                    itens = resumo.Itens,
                    proximoPasso = "Mostre os motivos ao usuário, corrija os itens recusados e chame de novo sem código."
                }));
            }

            var codigo = situacao == SituacaoConfirmacao.MesmoTurno
                ? codigoInformado!
                : await confirmacoes.EmitirAsync(ferramenta.Name, contexto, impressao, cancellationToken);
            return new ResultadoFerramenta(AgenteJson.Serializar(new
            {
                status = "aguardando_confirmacao",
                operacao = ferramenta.Name,
                lote = true,
                atomico,
                resumo = resumo.Resumo,
                itens = resumo.Itens,
                avisos = MensagensConfirmacao.Aviso(situacao) is { } aviso ? new[] { aviso } : null,
                confirmacao = codigo,
                proximoPasso = "Nada foi gravado. Mostre ao usuário o resumo (quantos ok e quantos recusados, com os motivos) e peça um \"sim\". " +
                    $"Depois chame {ferramenta.Name} de novo com os MESMOS itens e \"confirmacao\": \"{codigo}\". Itens recusados na prévia serão pulados."
            }), true);
        }

        var operacaoId = operacaoCorrente?.Iniciar();
        try
        {
            var resultado = await lote.ExecutarAsync(itens, executarItem, atomico, cancellationToken);
            var relatorio = Relatorio(resultado);
            return new ResultadoFerramenta(AgenteJson.Serializar(new
            {
                status = "concluido",
                sucesso = resultado.Ok > 0,
                operacao = ferramenta.Name,
                lote = true,
                atomico,
                resumo = relatorio.Resumo,
                itens = relatorio.Itens,
                operacaoId = resultado.OperacaoId ?? (resultado.Ok > 0 ? operacaoId : null),
                desfazer = resultado.Ok > 0 ? "Para desfazer o lote inteiro (até 60 segundos), chame desfazer_operacao com o operacaoId." : null
            }), resultado.Ok > 0);
        }
        finally
        {
            operacaoCorrente?.Encerrar();
        }
    }

    private static (object Resumo, object Itens) Relatorio(Common.Lote.ResultadoLote r) =>
        (new { total = r.Total, ok = r.Ok, recusados = r.Recusados, erros = r.Erros },
         r.Itens.Select(i => new { indice = i.Indice, status = i.Status, id = i.Id, motivo = i.Motivo, detalhe = i.Detalhe }).ToList());

    private async Task<Common.Lote.ResultadoItem> ExecutarItemDeLoteAsync(
        IFinanceTool ferramenta, JsonObject itemOriginal, ToolContext contexto, CancellationToken cancellationToken)
    {
        var item = (JsonObject)itemOriginal.DeepClone();
        if (ferramenta is not IFerramentaComResolucaoPropria)
        {
            var resolucao = await resolvedorArgumentos.ResolverAsync(item, cancellationToken);
            if (resolucao.Pendencias.Count > 0)
                return Common.Lote.ResultadoItem.Recusado(resolucao.Pendencias[0].Mensagem);
        }

        var resultado = await ExecutarComErrosEstruturadosAsync(
            ferramenta,
            () => ferramenta is Operacoes.OperacaoTool operacaoTool
                ? operacaoTool.ExecutarItemDeLoteAsync(item.ToJsonString(), contexto, cancellationToken)
                : ferramenta.ExecuteAsync(item.ToJsonString(), contexto, cancellationToken),
            [],
            cancellationToken);
        var saida = AgenteJson.TentarObjeto(resultado.Saida);
        if (!resultado.Sucesso)
        {
            var motivo = saida?["erro"]?.ToString() ?? saida?["mensagem"]?.ToString() ?? "Item recusado.";
            return new Common.Lote.ResultadoItem(false, null, motivo,
                Erro: saida?["codigo"]?.ToString() == CodigoErroFerramenta.ErroInterno);
        }

        return Common.Lote.ResultadoItem.Sucesso(PrimeiroId(saida), saida?["mensagem"]?.ToString());
    }

    /// <summary>Id do registro afetado na saída da ferramenta ("id" ou "xxxId", no topo ou um nível abaixo).</summary>
    private static Guid? PrimeiroId(JsonObject? obj, int profundidade = 0)
    {
        if (obj is null || profundidade > 2)
            return null;
        foreach (var (chave, valor) in obj)
        {
            if (valor is JsonValue jv && (chave == "id" || chave.EndsWith("Id", StringComparison.Ordinal))
                && chave != "operacaoId" && Guid.TryParse(jv.ToString(), out var id))
                return id;
        }

        foreach (var (_, valor) in obj)
        {
            if (valor is JsonObject filho && PrimeiroId(filho, profundidade + 1) is { } id)
                return id;
        }

        return null;
    }

    /// <summary>
    /// Roda a escrita em simulação (rollback) só para validar: devolve o erro estruturado
    /// quando a operação é inválida, ou null quando ela passaria na execução de verdade.
    /// </summary>
    /// <summary>Simula a escrita com rollback; a saída de sucesso pode trazer a prévia (contagens) para o resumo.</summary>
    private async Task<ResultadoFerramenta> ValidarSimulandoAsync(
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
        return resultado;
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
        catch (ContaDuplicadaException ex)
        {
            return Falha(ErroFerramenta.Criar(
                CodigoErroFerramenta.ContaDuplicada,
                ex.Message + " " + string.Join("; ", ex.Duplicadas.Select(d => $"{d.Descricao} ({d.PessoaNome}, {d.ValorLiquido:N2}, vence {d.DataVencimento:dd/MM/yyyy})")),
                campo: "criarMesmoAssim",
                opcoes: [new OpcaoSugerida("true", "Criar mesmo assim"), new OpcaoSugerida("false", "Não criar")],
                proximoPasso: "Mostre as contas parecidas ao usuário; se ele confirmar que não é duplicata, repita com criarMesmoAssim=true."));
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
