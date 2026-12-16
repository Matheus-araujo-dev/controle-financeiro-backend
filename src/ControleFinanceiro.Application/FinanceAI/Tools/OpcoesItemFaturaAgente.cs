using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Conciliacao;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Contracts.Financeiro.Common;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Opções por item que a tela de revisão de fatura expõe e as ferramentas do agente
/// (confirmar_importacao_fatura, criar_item_conciliacao, vincular_item_conciliacao)
/// compartilham: recebedor/pagador/categoria do item, rateio, recorrência, reembolso,
/// pagadores adicionais e o que aprender do estabelecimento. Só resolve nomes para IDs;
/// quem grava é o mesmo serviço da tela, com as mesmas validações e bloqueios.
/// </summary>
internal sealed record OpcoesItemLidas(
    OpcoesItemFaturaAgente Opcoes,
    string? RecebedorNomeNovo,
    string? FormaPagamentoNome);

internal sealed class LeitorOpcoesItemFatura(IReferenciaResolver referencias)
{
    /// <summary>Campos que a memória do estabelecimento sabe lembrar (mesmos da tela).</summary>
    internal static readonly string[] CamposAprendiveis =
    [
        "descricao", "pagadorId", "recebedorId", "rateios", "ehRecorrente",
        "gerarReembolso", "reembolsoPagadoresIds", "pagadoresAdicionaisIds"
    ];

    /// <summary>
    /// Lê as opções do item. <paramref name="valorItem"/> e <paramref name="vencimentoPadrao"/>
    /// preenchem os padrões do reembolso/rateio como a tela faz; <paramref name="diaRecorrenciaPadrao"/>
    /// e <paramref name="inicioRecorrenciaPadrao"/> são o padrão de recorrência de cada ferramenta.
    /// </summary>
    public async Task<(OpcoesItemLidas? Lidas, string? Erro)> LerAsync(
        JsonNode? node,
        decimal valorItem,
        DateOnly vencimentoPadrao,
        int diaRecorrenciaPadrao,
        DateOnly inicioRecorrenciaPadrao,
        string descricaoPadrao,
        bool permitirRecebedorNovo,
        CancellationToken ct)
    {
        if (node is not JsonObject obj)
            return (new OpcoesItemLidas(new OpcoesItemFaturaAgente(), null, null), null);

        Guid? recebedorId = null;
        string? recebedorNomeNovo = null;
        var recebedorNome = Texto(obj, "recebedorNome");
        if (recebedorNome is not null)
        {
            var (id, erro) = await ResolverPessoaAsync(recebedorNome, "Recebedor", ct);
            if (erro is not null && !permitirRecebedorNovo) return (null, erro);
            if (erro is not null && (erro.Contains("ambíguo", StringComparison.Ordinal) || erro.Contains("inativo", StringComparison.Ordinal))) return (null, erro);
            recebedorId = id;
            recebedorNomeNovo = id is null ? recebedorNome : null;
        }
        else if (Guid.TryParse(Texto(obj, "recebedorId"), out var recebedorGuid))
        {
            recebedorId = recebedorGuid;
        }

        Guid? pagadorId = null;
        var pagadorNome = Texto(obj, "pagadorNome");
        if (pagadorNome is not null)
        {
            var (id, erro) = await ResolverPessoaAsync(pagadorNome, "Pagador", ct);
            if (erro is not null) return (null, erro);
            pagadorId = id;
        }
        else if (Guid.TryParse(Texto(obj, "pagadorId"), out var pagadorGuid))
        {
            pagadorId = pagadorGuid;
        }

        var (rateios, erroRateios) = await LerRateiosAsync(obj, TipoReferencia.CategoriaDespesa, valorItem, ct);
        if (erroRateios is not null) return (null, erroRateios);

        if (rateios is null && Texto(obj, "contaGerencialNome") is { } categoriaNome)
        {
            var (id, erro) = await ResolverCategoriaAsync(categoriaNome, TipoReferencia.CategoriaDespesa, ct);
            if (erro is not null) return (null, erro);
            rateios = [new RateioRequest(id!.Value, valorItem)];
        }
        else if (rateios is null && Guid.TryParse(Texto(obj, "contaGerencialId"), out var categoriaGuid))
        {
            rateios = [new RateioRequest(categoriaGuid, valorItem)];
        }

        var (recorrencia, erroRecorrencia) = LerRecorrencia(obj, diaRecorrenciaPadrao, inicioRecorrenciaPadrao);
        if (erroRecorrencia is not null) return (null, erroRecorrencia);

        var (reembolso, erroReembolso) = await LerReembolsoAsync(
            obj["reembolso"] as JsonObject, valorItem, vencimentoPadrao, descricaoPadrao, ct);
        if (erroReembolso is not null) return (null, erroReembolso);

        var (adicionais, erroAdicionais) = await LerPagadoresAsync(obj, "pagadoresAdicionaisNomes", "pagadoresAdicionaisIds", ct);
        if (erroAdicionais is not null) return (null, erroAdicionais);

        IReadOnlyList<decimal>? valoresPorPagador = null;
        if (obj["valoresPorPagador"] is JsonArray valores)
        {
            var lidos = new List<decimal>();
            foreach (var valor in valores)
            {
                if (Numero(valor) is not { } numero)
                    return (null, "valoresPorPagador deve ser uma lista de valores em reais.");
                lidos.Add(numero);
            }
            valoresPorPagador = lidos;
        }

        ModoDivisaoConta? modoDivisao = null;
        if (Texto(obj, "modoDivisao") is { } modoTexto)
        {
            modoDivisao = LerModoDivisao(modoTexto);
            if (modoDivisao is null)
                return (null, "modoDivisao deve ser \"cada\" (uma conta por pagador) ou \"unica\" (uma conta com as cotas).");
        }

        IReadOnlyList<string>? campos = null;
        if (obj["camposParaAprender"] is JsonArray camposNode)
        {
            var lidos = camposNode.Select(c => c?.GetValue<string>()).OfType<string>().ToList();
            var invalidos = lidos.Where(c => !CamposAprendiveis.Contains(c, StringComparer.Ordinal)).ToList();
            if (invalidos.Count > 0)
                return (null, $"camposParaAprender inválido(s): {string.Join(", ", invalidos)}. Use: {string.Join(", ", CamposAprendiveis)}.");
            campos = lidos;
        }

        var opcoes = new OpcoesItemFaturaAgente(
            RecebedorId: recebedorId,
            PagadorId: pagadorId,
            Rateios: rateios,
            Recorrencia: recorrencia,
            Reembolso: reembolso,
            Aprender: Booleano(obj, "aprender"),
            CamposParaAprender: campos,
            Descricao: Texto(obj, "descricaoLancamento") ?? Texto(obj, "descricaoItem"),
            Observacao: Texto(obj, "observacao"),
            PagadoresAdicionaisIds: adicionais,
            ValoresPorPagador: valoresPorPagador,
            ModoDivisao: modoDivisao);

        return (new OpcoesItemLidas(opcoes, recebedorNomeNovo, Texto(obj, "formaPagamentoNome")), null);
    }

    private async Task<(ReembolsoFaturaConfig? Reembolso, string? Erro)> LerReembolsoAsync(
        JsonObject? node, decimal valorItem, DateOnly vencimentoPadrao, string descricaoPadrao, CancellationToken ct)
    {
        if (node is null) return (null, null);

        var (pagadores, erroPagadores) = await LerPagadoresAsync(node, "pagadoresNomes", "pagadoresIds", ct);
        if (erroPagadores is not null) return (null, erroPagadores);
        if (pagadores is null && Texto(node, "pagadorNome") is { } pagadorNome)
        {
            var (id, erro) = await ResolverPessoaAsync(pagadorNome, "Pagador do reembolso", ct);
            if (erro is not null) return (null, erro);
            pagadores = [id!.Value];
        }
        if (pagadores is null || pagadores.Count == 0)
            return (null, "reembolso.pagadoresNomes é obrigatório para gerar reembolso do item.");

        Guid formaId;
        var formaNome = Texto(node, "formaPagamentoNome");
        if (formaNome is not null)
        {
            var forma = await referencias.ResolverAsync(TipoReferencia.FormaPagamento, formaNome, ct);
            if (forma.Status != StatusResolucao.Resolvida || forma.Item is null) return (null, ErroResolucao("Forma de pagamento do reembolso", formaNome, forma));
            formaId = forma.Item.Id;
        }
        else if (Guid.TryParse(Texto(node, "formaPagamentoId"), out var formaGuid))
        {
            formaId = formaGuid;
        }
        else
        {
            return (null, "reembolso.formaPagamentoNome é obrigatório para gerar reembolso do item.");
        }

        var valorTotal = Numero(node["valorTotal"]) ?? valorItem;
        if (valorTotal <= 0)
            return (null, "reembolso.valorTotal deve ser positivo.");

        var vencimento = Data(node, "dataVencimento") ?? vencimentoPadrao;
        if (Texto(node, "dataVencimento") is not null && Data(node, "dataVencimento") is null)
            return (null, "reembolso.dataVencimento inválida. Use DD/MM/YYYY.");

        // Rateio do reembolso é de receita; sem rateio informado, a tela usa a conta
        // contrária da categoria do item — aqui exigimos a categoria para não inventar uma.
        var (rateios, erroRateios) = await LerRateiosAsync(node, TipoReferencia.CategoriaReceita, valorTotal, ct);
        if (erroRateios is not null) return (null, erroRateios);
        if (rateios is null && Texto(node, "contaGerencialNome") is { } categoriaNome)
        {
            var (id, erro) = await ResolverCategoriaAsync(categoriaNome, TipoReferencia.CategoriaReceita, ct);
            if (erro is not null) return (null, erro);
            rateios = [new RateioRequest(id!.Value, valorTotal)];
        }
        if (rateios is null)
            return (null, "Informe reembolso.contaGerencialNome (categoria de receita) ou reembolso.rateios para gerar o reembolso.");

        var descricao = Texto(node, "descricao") ?? $"Reembolso - {descricaoPadrao}";
        if (descricao.Length > 200) descricao = descricao[..200];

        return (new ReembolsoFaturaConfig(
            Booleano(node, "parcelarIgual") ?? false,
            valorTotal,
            pagadores,
            formaId,
            vencimento,
            descricao,
            Texto(node, "observacao"),
            rateios), null);
    }

    private async Task<(IReadOnlyList<RateioRequest>? Rateios, string? Erro)> LerRateiosAsync(
        JsonObject node, TipoReferencia tipoCategoria, decimal valorEsperado, CancellationToken ct)
    {
        if (node["rateios"] is not JsonArray lista || lista.Count == 0)
            return (null, null);

        var rateios = new List<RateioRequest>();
        foreach (var item in lista)
        {
            if (item is not JsonObject rateio)
                return (null, "Cada rateio deve ser um objeto com contaGerencialNome e valor.");
            if (Numero(rateio["valor"]) is not { } valor || valor == 0)
                return (null, "Cada rateio precisa de valor diferente de zero.");

            Guid categoriaId;
            if (Texto(rateio, "contaGerencialNome") is { } nome)
            {
                var (id, erro) = await ResolverCategoriaAsync(nome, tipoCategoria, ct);
                if (erro is not null) return (null, erro);
                categoriaId = id!.Value;
            }
            else if (Guid.TryParse(Texto(rateio, "contaGerencialId"), out var guid))
            {
                categoriaId = guid;
            }
            else
            {
                return (null, "Cada rateio precisa de contaGerencialNome.");
            }
            rateios.Add(new RateioRequest(categoriaId, valor));
        }

        if (rateios.Sum(r => r.Valor) != valorEsperado)
            return (null, $"Os rateios somam {rateios.Sum(r => r.Valor):0.00} e devem fechar o valor do item ({valorEsperado:0.00}).");
        return (rateios, null);
    }

    private async Task<(IReadOnlyList<Guid>? Ids, string? Erro)> LerPagadoresAsync(
        JsonObject node, string campoNomes, string campoIds, CancellationToken ct)
    {
        var ids = new List<Guid>();
        if (node[campoIds] is JsonArray listaIds)
        {
            foreach (var item in listaIds)
            {
                var texto = item is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                if (texto is null) continue;
                if (Guid.TryParse(texto, out var guid)) ids.Add(guid);
                else
                {
                    var (id, erro) = await ResolverPessoaAsync(texto, "Pagador", ct);
                    if (erro is not null) return (null, erro);
                    ids.Add(id!.Value);
                }
            }
        }
        if (node[campoNomes] is JsonArray listaNomes)
        {
            foreach (var item in listaNomes)
            {
                var nome = item is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                if (string.IsNullOrWhiteSpace(nome)) continue;
                var (id, erro) = await ResolverPessoaAsync(nome, "Pagador", ct);
                if (erro is not null) return (null, erro);
                ids.Add(id!.Value);
            }
        }
        return (ids.Count == 0 ? null : ids.Distinct().ToList(), null);
    }

    private static (RecorrenciaConfigRequest? Recorrencia, string? Erro) LerRecorrencia(
        JsonObject obj, int diaPadrao, DateOnly inicioPadrao)
    {
        var node = obj["recorrencia"];
        var ehRecorrente = Booleano(obj, "ehRecorrente");
        if (node is null && ehRecorrente is not true)
            return (null, null);
        if (node is JsonValue valor && valor.TryGetValue<bool>(out var ligada))
        {
            if (!ligada) return (null, null);
            node = null;
        }

        var dados = node as JsonObject;
        var dia = Inteiro(dados, "diaVencimento") ?? Inteiro(dados, "dia") ?? Inteiro(obj, "recorrenciaDiaVencimento") ?? diaPadrao;
        if (dia is < 1 or > 31)
            return (null, "recorrencia.diaVencimento deve ficar entre 1 e 31.");

        var tipoDiaTexto = (Texto(dados, "tipoDia") ?? Texto(obj, "recorrenciaTipoDia") ?? "diaFixo")
            .Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        var tipoDia = tipoDiaTexto switch
        {
            "diafixo" or "fixo" => TipoDiaRecorrencia.DiaFixo,
            "diautil" or "útil" or "util" => TipoDiaRecorrencia.DiaUtil,
            _ => (TipoDiaRecorrencia?)null
        };
        if (tipoDia is null)
            return (null, "recorrencia.tipoDia deve ser diaFixo ou diaUtil.");

        DateOnly? dataFim = null;
        var dataFimTexto = Texto(dados, "dataFim") ?? Texto(obj, "recorrenciaDataFim");
        if (dataFimTexto is not null)
        {
            dataFim = LerData(dataFimTexto);
            if (dataFim is null)
                return (null, "recorrencia.dataFim inválida. Use DD/MM/YYYY.");
        }

        var inicio = Data(dados, "dataInicio") ?? inicioPadrao;
        return (new RecorrenciaConfigRequest(
            TipoPeriodicidadeRecorrencia.Mensal,
            tipoDia.Value,
            dia,
            inicio,
            dataFim,
            Booleano(dados, "permiteEdicaoOcorrenciaIndividual") ?? false,
            Texto(dados, "observacao")), null);
    }

    private async Task<(Guid? Id, string? Erro)> ResolverPessoaAsync(string nome, string rotulo, CancellationToken ct)
    {
        var resolucao = await referencias.ResolverAsync(TipoReferencia.Pessoa, nome, ct);
        return resolucao.Status == StatusResolucao.Resolvida && resolucao.Item is { } item ? (item.Id, null) : (null, ErroResolucao(rotulo, nome, resolucao));
    }

    private async Task<(Guid? Id, string? Erro)> ResolverCategoriaAsync(string nome, TipoReferencia tipo, CancellationToken ct)
    {
        var resolucao = await referencias.ResolverAsync(tipo, nome, ct);
        return resolucao.Status == StatusResolucao.Resolvida && resolucao.Item is { } item ? (item.Id, null) : (null, ErroResolucao("Conta gerencial", nome, resolucao));
    }

    internal static string ErroResolucao(string rotulo, string termo, ResolucaoReferencia resolucao) =>
        resolucao.Status == StatusResolucao.Ambigua
            ? $"{rotulo} '{termo}' é ambíguo ({string.Join(", ", resolucao.Candidatos.Select(c => c.Nome))}). Pergunte ao usuário qual usar."
            : resolucao.Status == StatusResolucao.Inativa
                ? $"{rotulo} '{resolucao.Item?.Nome ?? termo}' está inativo e não pode ser usado em lançamentos. Reative no cadastro ou escolha outra opção ativa."
                : $"{rotulo} '{termo}' não encontrado.";

    internal static string? Texto(JsonObject? obj, string campo) =>
        obj?[campo] is JsonValue v && v.TryGetValue<string>(out var texto) && !string.IsNullOrWhiteSpace(texto)
            ? texto.Trim()
            : null;

    private static bool? Booleano(JsonObject? obj, string campo) =>
        obj?[campo] is JsonValue v && v.TryGetValue<bool>(out var valor) ? valor : null;

    private static int? Inteiro(JsonObject? obj, string campo)
    {
        if (obj?[campo] is not JsonValue v) return null;
        if (v.TryGetValue<int>(out var inteiro)) return inteiro;
        return v.TryGetValue<string>(out var texto) && int.TryParse(texto, out var lido) ? lido : null;
    }

    private static decimal? Numero(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<decimal>(out var numero)) return numero;
        if (v.TryGetValue<double>(out var duplo)) return (decimal)duplo;
        return v.TryGetValue<string>(out var texto)
            && decimal.TryParse(texto.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.'),
                NumberStyles.Number, CultureInfo.InvariantCulture, out var lido)
            ? lido
            : null;
    }

    private static DateOnly? Data(JsonObject? obj, string campo) =>
        Texto(obj, campo) is { } texto ? LerData(texto) : null;

    internal static DateOnly? LerData(string texto) =>
        DateOnly.TryParseExact(texto, ["dd/MM/yyyy", "dd/MM/yy", "d/M/yyyy", "yyyy-MM-dd"],
            CultureInfo.GetCultureInfo("pt-BR"), DateTimeStyles.None, out var data) ? data : null;

    /// <summary>"cada" = uma conta por pagador; "unica" = uma conta com as cotas de cada participante.</summary>
    internal static ModoDivisaoConta? LerModoDivisao(string? texto) =>
        texto?.Trim().ToLowerInvariant() switch
        {
            "cada" or "contaporpessoa" => ModoDivisaoConta.ContaPorPessoa,
            "unica" or "única" or "contaunica" => ModoDivisaoConta.ContaUnica,
            _ => null
        };

    /// <summary>Fragmento de schema das opções por item, reusado nas três ferramentas.</summary>
    internal const string SchemaOpcoes = """
        "recebedorNome": { "type": "string", "description": "Recebedor deste item (sobrepõe memória/IA). Se não existir, vira pessoa avulsa." },
        "pagadorNome": { "type": "string", "description": "Pagador deste item (sobrepõe memória/IA/padrão)." },
        "contaGerencialNome": { "type": "string", "description": "Categoria de despesa deste item (sobrepõe memória/IA)." },
        "rateios": { "type": "array", "description": "Rateio do item por categoria; a soma deve fechar o valor do item.", "items": { "type": "object", "properties": { "contaGerencialNome": { "type": "string" }, "valor": { "type": "number" } }, "required": ["contaGerencialNome", "valor"] } },
        "recorrencia": { "type": "object", "description": "Recorrência mensal do lançamento criado deste item, como na tela.", "properties": { "diaVencimento": { "type": "integer", "description": "Dia do vencimento (1-31)" }, "tipoDia": { "type": "string", "enum": ["diaFixo", "diaUtil"] }, "dataFim": { "type": "string", "description": "Última ocorrência DD/MM/YYYY (opcional)" }, "observacao": { "type": "string" }, "permiteEdicaoOcorrenciaIndividual": { "type": "boolean" } } },
        "ehRecorrente": { "type": "boolean", "description": "Atalho para recorrência mensal com os padrões da ferramenta." },
        "reembolso": { "type": "object", "description": "Gera reembolso deste item, como na tela. Estorno (valor negativo) não gera reembolso.", "properties": { "pagadoresNomes": { "type": "array", "items": { "type": "string" }, "description": "Quem deve reembolsar" }, "formaPagamentoNome": { "type": "string" }, "contaGerencialNome": { "type": "string", "description": "Categoria de receita do reembolso" }, "rateios": { "type": "array", "items": { "type": "object", "properties": { "contaGerencialNome": { "type": "string" }, "valor": { "type": "number" } }, "required": ["contaGerencialNome", "valor"] } }, "valorTotal": { "type": "number", "description": "Padrão: valor do item" }, "parcelarIgual": { "type": "boolean", "description": "Parcelar igual à compra (padrão false)" }, "dataVencimento": { "type": "string", "description": "DD/MM/YYYY; padrão: vencimento da fatura" }, "descricao": { "type": "string" }, "observacao": { "type": "string" } }, "required": ["pagadoresNomes", "formaPagamentoNome"] },
        "pagadoresAdicionaisNomes": { "type": "array", "items": { "type": "string" }, "description": "Pagadores adicionais dividindo o item (como na tela)." },
        "valoresPorPagador": { "type": "array", "items": { "type": "number" }, "description": "Valor de cada pagador (principal + adicionais), somando o item." },
        "modoDivisao": { "type": "string", "enum": ["unica", "cada"], "description": "Com pagadores adicionais (sem padrão: escolha pelo caso): \"unica\" cria UMA conta (no pagador principal) com a cota de cada um — use para compra compartilhada, que é uma cobrança só; aceita recorrência. \"cada\" cria uma conta separada por pagador — só quando cada pessoa tem a própria cobrança; não aceita recorrência. Detalhes: consultar_manual('visao_geral', 'divisao')." },
        "aprender": { "type": "boolean", "description": "Lembrar as preferências deste estabelecimento para próximas importações (padrão true, como a tela; envie false para não aprender)." },
        "camposParaAprender": { "type": "array", "items": { "type": "string", "enum": ["descricao", "pagadorId", "recebedorId", "rateios", "ehRecorrente", "gerarReembolso", "reembolsoPagadoresIds", "pagadoresAdicionaisIds"] }, "description": "Quais campos lembrar; omitido = todos." },
        "observacao": { "type": "string", "description": "Observação do lançamento criado deste item." }
        """;
}
