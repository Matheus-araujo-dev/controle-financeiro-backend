using ControleFinanceiro.Application.FinanceAI.Manual;
using ControleFinanceiro.Application.FinanceAI.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

/// <summary>
/// Manual do MCP consultável pelo próprio modelo: sem argumentos, o índice de todas as
/// ferramentas por grupo; com <c>ferramenta</c>, o manual dela (quando usar, campos gerados do
/// schema, regras, receitas, erros comuns e sequência de chamadas); com <c>secao</c>, só aquele
/// trecho. "visao_geral" traz os conceitos e regras de negócio. A lista de ferramentas é
/// resolvida na execução (não no construtor) porque esta ferramenta também é uma delas.
/// </summary>
public sealed class ConsultarManualTool(IServiceProvider servicos) : IFinanceTool
{
    /// <summary>Margem abaixo do teto de saída do executor (PERF-03) para o envelope JSON.</summary>
    internal const int MaximoConteudo = ExecutorFerramentas.MaximoCaracteresSaida - 2_500;

    /// <summary>Tamanho de cada parte do manual completo (cabe com o índice e o escape do JSON).</summary>
    public const int TamanhoParteManualCompleto = 7_000;

    public string Name => "consultar_manual";

    public string Description =>
        "Manual do MCP. Sem argumentos: índice de todas as ferramentas por grupo, com o propósito de cada uma. " +
        "Com 'ferramenta': o manual dela — quando usar e quando NÃO usar, todos os campos (tipo, obrigatório, valores, padrão), " +
        "regras de negócio, diferenças entre opções parecidas, receitas JSON prontas, erros comuns e a sequência de chamadas. " +
        "Use 'secao' para um trecho. ferramenta='manual_completo' devolve o MANUAL COMPLETO do sistema (conceitos, entidades, status, " +
        "regras de negócio, fluxos, endpoints e catálogo de todas as ferramentas) em partes: chame com parte=1, 2, 3… até 'proximaParte' " +
        "vir vazio — leia-o antes de qualquer operação (é o mesmo conteúdo do recurso MCP manual://completo). ferramenta='visao_geral' explica os conceitos (membros × recebedores, fatura, parcelas, " +
        "recorrência, divisão \"unica\" × \"cada\", rateio, códigos de pagamento, confirmação, lote, lixeira, desfazer). " +
        "Consulte antes de usar pela primeira vez uma ferramenta que grava.";

    public string InputSchema =>
        """
        {"type":"object","properties":{
          "ferramenta":{"type":"string","description":"Nome da ferramenta (ex.: criar_lancamento) ou 'visao_geral'. Omitido: índice de todas."},
          "secao":{"type":"string","description":"Chave de uma seção (ex.: divisao, receitas, campos, erros_comuns). Omitido: o manual inteiro (ou as seções que couberem)."},
          "parte":{"type":"integer","minimum":1,"description":"Só com ferramenta='manual_completo': número da parte (1, 2, 3…). Padrão: 1."}
        }}
        """;

    public Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var entrada = AgenteJson.TentarObjeto(inputJson);
        var nome = entrada?["ferramenta"]?.ToString()?.Trim();
        var secao = entrada?["secao"]?.ToString()?.Trim();
        var ferramentas = servicos.GetServices<IFinanceTool>().ToList();

        if (string.IsNullOrEmpty(nome))
        {
            return Task.FromResult(AgenteJson.Serializar(new
            {
                manual = "indice",
                conteudo = ManualMcp.Markdown(ManualMcp.Indice(ferramentas)),
                proximoPasso = "Chame consultar_manual com 'ferramenta' (e opcionalmente 'secao') para o manual completo de uma ferramenta."
            }));
        }

        if (string.Equals(nome, ManualCompleto.Nome, StringComparison.OrdinalIgnoreCase)
            || string.Equals(nome, "completo", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(ParteManualCompleto(entrada?["parte"]?.ToString()));

        ManualFerramenta? manual;
        if (string.Equals(nome, ConteudoManual.VisaoGeral, StringComparison.OrdinalIgnoreCase))
            manual = ManualMcp.VisaoGeral();
        else
            manual = ferramentas.FirstOrDefault(f => string.Equals(f.Name, nome, StringComparison.OrdinalIgnoreCase)) is { } ferramenta
                ? ManualMcp.Montar(ferramenta)
                : null;

        if (manual is null)
        {
            var parecidas = ferramentas.Where(f => f.Name.Contains(nome, StringComparison.OrdinalIgnoreCase)).ToList();
            return Task.FromResult(ErroFerramenta.Criar(
                CodigoErroFerramenta.EntradaInvalida,
                $"Ferramenta '{nome}' não existe.",
                campo: "ferramenta",
                opcoes: (parecidas.Count > 0 ? parecidas : ferramentas)
                    .Select(f => new OpcaoSugerida(f.Name, f.Name))
                    .Prepend(new OpcaoSugerida(ConteudoManual.VisaoGeral, "Visão geral (conceitos e regras)"))
                    .Prepend(new OpcaoSugerida(ManualCompleto.Nome, "Manual completo do sistema (em partes)"))
                    .ToList(),
                proximoPasso: "Chame consultar_manual sem argumentos para ver o índice."));
        }

        var chaves = manual.Secoes.Select(s => s.Chave).ToList();
        if (!string.IsNullOrEmpty(secao))
        {
            var escolhida = manual.Secoes.FirstOrDefault(s => string.Equals(s.Chave, secao, StringComparison.OrdinalIgnoreCase));
            if (escolhida is null)
            {
                return Task.FromResult(ErroFerramenta.Criar(
                    CodigoErroFerramenta.EntradaInvalida,
                    $"A seção '{secao}' não existe no manual de {manual.Ferramenta}.",
                    campo: "secao",
                    opcoes: manual.Secoes.Select(s => new OpcaoSugerida(s.Chave, s.Titulo)).ToList()));
            }

            return Task.FromResult(AgenteJson.Serializar(new
            {
                manual = manual.Ferramenta,
                secao = escolhida.Chave,
                secoes = chaves,
                conteudo = Limitar(ManualMcp.Markdown([escolhida]))
            }));
        }

        // Inteiro quando cabe; senão as seções na ordem até o teto e a lista do que ficou de fora.
        var incluidas = manual.Secoes.ToList();
        string saida;
        while (true)
        {
            var omitidas = chaves.Skip(incluidas.Count).ToList();
            var conteudo = ManualMcp.Markdown(incluidas);
            if (incluidas.Count == 1 && conteudo.Length > MaximoConteudo)
                conteudo = Limitar(conteudo);

            saida = AgenteJson.Serializar(new
            {
                manual = manual.Ferramenta,
                resumo = manual.Resumo,
                tipo = manual.SomenteLeitura ? "leitura" : "escrita",
                aceitaLote = manual.AceitaLote,
                secoes = chaves,
                secoesNaoIncluidas = omitidas.Count > 0 ? omitidas : null,
                conteudo,
                proximoPasso = omitidas.Count > 0
                    ? $"O manual é maior que uma resposta: chame consultar_manual com ferramenta '{manual.Ferramenta}' e secao = uma de: {string.Join(", ", omitidas)}."
                    : null
            });

            if (saida.Length <= ExecutorFerramentas.MaximoCaracteresSaida || incluidas.Count == 1)
                return Task.FromResult(saida);
            incluidas.RemoveAt(incluidas.Count - 1);
        }
    }

    public static string ParteManualCompleto(string? parteInformada)
    {
        var partes = ManualCompleto.Partes(TamanhoParteManualCompleto);
        var numero = 1;
        if (!string.IsNullOrWhiteSpace(parteInformada)
            && (!int.TryParse(parteInformada, out numero) || numero < 1 || numero > partes.Count))
        {
            return ErroFerramenta.Criar(
                CodigoErroFerramenta.EntradaInvalida,
                $"A parte '{parteInformada}' não existe: o manual completo tem {partes.Count} partes (1 a {partes.Count}).",
                campo: "parte",
                proximoPasso: $"Chame consultar_manual com ferramenta '{ManualCompleto.Nome}' e parte entre 1 e {partes.Count}.");
        }

        var parte = partes[numero - 1];
        return AgenteJson.Serializar(new
        {
            manual = ManualCompleto.Nome,
            recurso = ManualCompleto.Uri,
            parte = parte.Numero,
            totalPartes = partes.Count,
            titulos = parte.Titulos,
            conteudo = parte.Conteudo,
            proximaParte = parte.Numero < partes.Count ? parte.Numero + 1 : (int?)null,
            proximoPasso = parte.Numero < partes.Count
                ? $"Continue a leitura: chame consultar_manual com ferramenta '{ManualCompleto.Nome}' e parte {parte.Numero + 1} (de {partes.Count})."
                : "Fim do manual completo."
        });
    }

    private static string Limitar(string conteudo) =>
        conteudo.Length <= MaximoConteudo ? conteudo : conteudo[..MaximoConteudo] + "\n…(seção cortada)";
}
