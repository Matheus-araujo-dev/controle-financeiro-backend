using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Adaptador do agente para o cadastro de pessoas: converte os argumentos e delega ao
/// <see cref="PessoaAppService"/> (mesmas regras da tela, sem cópia no agente — ARQ-01).
/// </summary>
public sealed class GerenciarPessoaTool(PessoaAppService pessoas, PessoaAvulsaAppService avulsas, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_pessoa";
    public string Description => "Gerencia pessoas (fornecedores, clientes, responsáveis): criar, atualizar, ativar, arquivar (= inativar) ou excluir (só sem nenhum vínculo; com vínculo, arquive); promover uma pessoa avulsa a cadastrada; mesclar uma pessoa (avulsa ou cadastro duplicado) noutra (move contas — inclusive de fatura fechada, sem mudar valor/vencimento/status —, recorrências, memórias, padrões e chaves; a confirmação mostra as contagens e os conflitos; chave Pix repetida fica a do destino); dispensar a sugestão de promover uma avulsa. Inclui as chaves Pix (chavesPix substitui a lista inteira; [] ou null remove todas). Na atualização, campo omitido mantém o atual e null ou \"\" limpa campo anulável (cpfCnpj, email, telefone, observacao, categorias padrão). Para buscar pessoas, use listar_pessoas.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":                      { "type": "string",  "enum": ["criar", "atualizar", "ativar", "inativar", "arquivar", "excluir", "promover", "mesclar", "dispensar_sugestao"], "description": "Ação a executar. Excluir só funciona sem nenhum vínculo (lançamentos etc.); com vínculo, use arquivar. promover: avulsa vira cadastrada. mesclar: junta a pessoa pessoaId (avulsa ou cadastrada duplicada) na pessoa destinoPessoaId. dispensar_sugestao: não sugerir promover esta avulsa por 90 dias e 3 novas contas." },
            "pessoaId":                  { "type": "string",  "description": "ID ou nome exato da pessoa (obrigatório para todas as ações, menos criar). Em mesclar, é a pessoa (avulsa ou cadastrada) que deixa de existir." },
            "destinoPessoaId":           { "type": "string",  "description": "Só em mesclar: ID ou nome da pessoa que recebe os vínculos da origem." },
            "nome":                      { "type": "string",  "description": "Nome da pessoa" },
            "tipoPessoa":                { "type": "string",  "enum": ["fisica", "juridica"], "description": "Tipo: fisica ou juridica (padrão: fisica)" },
            "cpfCnpj":                   { "type": "string",  "description": "CPF ou CNPJ (opcional)" },
            "email":                     { "type": "string",  "description": "E-mail (opcional)" },
            "telefone":                  { "type": "string",  "description": "Telefone (opcional)" },
            "observacao":                { "type": "string",  "description": "Observação (opcional)" },
            "ativo":                     { "type": "boolean", "description": "Se está ativo (padrão: true)" },
            "ehPagador":                 { "type": "boolean", "description": "Se paga contas da família (padrão: false). Membro da família = ehPagador e ehRecebedor true; fornecedor/loja/cliente = só um dos dois." },
            "ehRecebedor":               { "type": "boolean", "description": "Se recebe pagamentos, como fornecedor ou loja (padrão: true)" },
            "contaGerencialDespesaId":   { "type": "string",  "description": "Categoria padrão de despesa (opcional; null limpa na atualização)" },
            "contaGerencialReceitaId":   { "type": "string",  "description": "Categoria padrão de receita (opcional; null limpa na atualização)" },
            "chavesPix":                 { "type": "array", "items": { "type": "object", "properties": { "tipo": { "type": "string", "enum": ["cpfCnpj", "email", "telefone", "aleatoria"], "description": "Tipo da chave" }, "chave": { "type": "string", "description": "A chave Pix" }, "padrao": { "type": "boolean", "description": "true para a chave padrão (exatamente uma quando houver mais de uma chave; obrigatório marcar): vira o código de pagamento das contas a pagar deste recebedor sem código próprio. Com uma chave só, ela já é a padrão." } }, "required": ["tipo", "chave"] }, "description": "Chaves Pix da pessoa, como na tela. Na atualização substitui a lista inteira ([] ou null remove todas; omitir mantém as atuais)." }
          },
          "required": ["acao"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        return args.Texto("acao") switch
        {
            "criar" => await CriarAsync(args, cancellationToken),
            "atualizar" => await AtualizarAsync(args, cancellationToken),
            "ativar" => await DefinirAtivacaoAsync(args, true, cancellationToken),
            "inativar" or "arquivar" => await DefinirAtivacaoAsync(args, false, cancellationToken),
            "excluir" => await ExcluirAsync(args, cancellationToken),
            "promover" => await PromoverAsync(args, cancellationToken),
            "mesclar" => await MesclarAsync(args, cancellationToken),
            "dispensar_sugestao" => await DispensarSugestaoAsync(args, cancellationToken),
            _ => RespostaFerramenta.AcaoInvalida("criar", "atualizar", "ativar", "inativar", "arquivar", "excluir", "promover", "mesclar", "dispensar_sugestao")
        };
    }

    private async Task<string> CriarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var nome = args.TextoObrigatorio("nome", "Nome é obrigatório.");
        var pessoa = await pessoas.CriarAsync(new CriarPessoaRequest(
            nome,
            args.Opcao<PessoaTipo>("tipoPessoa") ?? PessoaTipo.Fisica,
            args.Texto("cpfCnpj"),
            args.Texto("email"),
            args.Texto("telefone"),
            args.Texto("observacao"),
            LerChavesPix(args) ?? [],
            // PRD-04: sem indicação, a pessoa é fornecedor (só recebedor), não membro da família.
            args.Booleano("ehPagador") ?? false,
            args.Booleano("ehRecebedor") ?? true,
            args.Id("contaGerencialDespesaId"),
            args.Id("contaGerencialReceitaId")), ct);

        if (args.Booleano("ativo") == false)
            pessoa = await pessoas.DefinirAtivacaoAsync(pessoa.Id, false, ct) ?? pessoa;

        return RespostaFerramenta.Sucesso($"Pessoa '{pessoa.Nome}' criada com sucesso.",
            new { pessoaId = pessoa.Id, chavesPix = DescreverChavesPix(pessoa) });
    }

    private async Task<string> AtualizarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("pessoaId");
        var atual = await pessoas.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.");

        // Campo omitido mantém o atual; null/"" limpa o anulável, como apagar na tela.
        // chavesPix presente substitui a lista inteira ([]/null remove todas).
        var pessoa = await pessoas.AtualizarAsync(id, new AtualizarPessoaRequest(
            args.Texto("nome") ?? atual.Nome,
            args.Opcao<PessoaTipo>("tipoPessoa") ?? atual.TipoPessoa,
            args.OuAtual("cpfCnpj", atual.CpfCnpj, () => args.Texto("cpfCnpj")),
            args.OuAtual("email", atual.Email, () => args.Texto("email")),
            args.OuAtual("telefone", atual.Telefone, () => args.Texto("telefone")),
            args.OuAtual("observacao", atual.Observacao, () => args.Texto("observacao")),
            LerChavesPix(args) ?? atual.ChavesPix.Select(c => new PessoaChavePixRequest(c.Tipo, c.Chave, c.Padrao)).ToArray(),
            args.Booleano("ehPagador") ?? atual.EhPagador,
            args.Booleano("ehRecebedor") ?? atual.EhRecebedor,
            args.OuAtual("contaGerencialDespesaId", atual.ContaGerencialDespesaId, () => args.Id("contaGerencialDespesaId")),
            args.OuAtual("contaGerencialReceitaId", atual.ContaGerencialReceitaId, () => args.Id("contaGerencialReceitaId"))), ct);

        if (pessoa is not null && args.Booleano("ativo") is { } ativo && ativo != pessoa.Ativo)
            pessoa = await pessoas.DefinirAtivacaoAsync(id, ativo, ct);

        return pessoa is null
            ? RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.")
            : RespostaFerramenta.Sucesso($"Pessoa '{pessoa.Nome}' atualizada com sucesso.",
                new { pessoaId = pessoa.Id, chavesPix = DescreverChavesPix(pessoa) });
    }

    private async Task<string> PromoverAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var pessoa = await avulsas.PromoverAsync(args.IdObrigatorio("pessoaId"), ct);
        return pessoa is null
            ? RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.")
            : RespostaFerramenta.Sucesso($"Pessoa '{pessoa.Nome}' agora é cadastrada (todos os lançamentos continuam ligados a ela).",
                new { pessoaId = pessoa.Id, status = pessoa.Status.ToString() });
    }

    /// <summary>
    /// Junção (avulsa ou cadastro duplicado): a primeira chamada (simulada pelo protocolo de
    /// confirmação) já traz em "previa" as contagens por tipo e os conflitos (o que é descartado);
    /// a chamada confirmada move tudo numa transação e manda a origem para a lixeira. Mesma regra
    /// e mesma prévia da tela (POST /pessoas/{id}/mesclar?simular=true).
    /// </summary>
    private async Task<string> MesclarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var origemId = args.IdObrigatorio("pessoaId");
        var destinoId = args.IdObrigatorio("destinoPessoaId");
        var resultado = await avulsas.MesclarAsync(origemId, destinoId, ct);
        if (resultado is null)
            return RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.");

        var movidos = DescreverMesclagem(resultado);
        var descartes = resultado.Conflitos.Where(c => !c.Bloqueia).Select(c => c.Descricao).ToList();
        var textoDescartes = descartes.Count == 0 ? string.Empty : $" Conflitos: {string.Join(" ", descartes)}";
        var tipo = resultado.OrigemStatus == PessoaStatus.Avulsa ? "avulsa" : "cadastro duplicado";
        return RespostaFerramenta.Sucesso(
            $"'{resultado.OrigemNome}' foi mesclada em '{resultado.DestinoNome}': {movidos}.{textoDescartes} A origem foi para a lixeira (restaurável por 30 dias, sem os vínculos movidos).",
            new
            {
                origemId = resultado.OrigemId,
                destinoId = resultado.DestinoId,
                movidos = resultado,
                referencias = resultado.Referencias,
                conflitos = resultado.Conflitos,
                previaConfirmacao = $"Juntar '{resultado.OrigemNome}' ({tipo}) em '{resultado.DestinoNome}' vai mover: {movidos} (valores, vencimentos, status e faturas não mudam).{textoDescartes} Depois, '{resultado.OrigemNome}' vai para a lixeira."
            });
    }

    internal static string DescreverMesclagem(MesclagemPessoaResponse r) =>
        new ContagemVinculosPessoa(r.ContasPagar, r.ContasReceber, r.Participacoes, r.Recorrencias, r.Planos, r.ComprasPlanejadas,
            r.ItensWhatsapp, r.CategoriasMembroPadrao, r.CartoesPadrao, r.ItensConciliacao, r.MemoriasEstabelecimento, r.ChavesPix,
            r.ContasBancarias, r.ReembolsosRecorrentes).Descrever();

    private async Task<string> DispensarSugestaoAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("pessoaId");
        return await avulsas.DispensarSugestaoAsync(id, ct)
            ? RespostaFerramenta.Sucesso("Sugestão dispensada: só volta depois de 90 dias e de 3 novas contas com esta pessoa.", new { pessoaId = id })
            : RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.");
    }

    private async Task<string> ExcluirAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("pessoaId");
        var atual = await pessoas.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.");

        // Mesma trava da tela: o serviço recusa com a lista de vínculos quando há algum.
        var exclusao = await pessoas.ExcluirComDetalheAsync(id, ct);
        var detalhe = exclusao.Detalhe is { } d ? $" ({d})" : string.Empty;
        return RespostaFerramenta.Sucesso(
            $"Pessoa '{atual.Nome}' movida para a lixeira (restaurável por 30 dias){detalhe}.",
            new { pessoaId = id, memoriasEstabelecimentoRemovidas = exclusao.MemoriasRemovidas });
    }

    /// <summary>
    /// Chaves Pix como vieram: null quando o campo foi omitido (manter as atuais na
    /// atualização); lista (vazia inclusive) quando presente. Tipo/chave inválidos são
    /// erro de validação aqui; duplicidade e formato da chave são do serviço da tela.
    /// </summary>
    private static PessoaChavePixRequest[]? LerChavesPix(ArgumentosFerramenta args)
    {
        if (!args.Presente("chavesPix"))
            return null;

        if (args.Nulo("chavesPix"))
            return []; // null explícito: remover todas.

        var lista = args.Lista("chavesPix")
            ?? throw ValidationExceptionFactory.Create("chavesPix",
                "chavesPix deve ser uma lista de objetos { tipo, chave } (use [] ou null para remover todas).");

        var chaves = new List<PessoaChavePixRequest>();
        foreach (var item in lista)
        {
            if (item is not JsonObject objeto)
                throw ValidationExceptionFactory.Create("chavesPix", "Cada chave Pix deve ser um objeto { tipo, chave }.");

            var tipoTexto = objeto["tipo"]?.GetValue<string>();
            var chave = objeto["chave"]?.GetValue<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(chave))
                throw ValidationExceptionFactory.Create("chavesPix", "Informe a chave Pix (campo 'chave').");

            var tipo = Normalizar(tipoTexto) switch
            {
                "cpfcnpj" or "cpf" or "cnpj" => PessoaChavePixTipo.CpfCnpj,
                "email" or "e-mail" => PessoaChavePixTipo.Email,
                "telefone" or "celular" => PessoaChavePixTipo.Telefone,
                "aleatoria" => PessoaChavePixTipo.Aleatoria,
                _ => throw ValidationExceptionFactory.Create("chavesPix",
                    $"'{tipoTexto}' não é um tipo de chave Pix válido. Use: cpfCnpj, email, telefone ou aleatoria.")
            };
            var padrao = objeto["padrao"] is JsonValue valorPadrao && valorPadrao.TryGetValue<bool>(out var marcado) && marcado;
            chaves.Add(new PessoaChavePixRequest(tipo, chave, padrao));
        }

        // Regra da chave padrão já na leitura, antes de pedir confirmação: com uma chave ela vira
        // a padrão; com mais de uma, uma (e só uma) precisa vir marcada — não escolhemos por ninguém.
        if (chaves.Count == 1)
            chaves[0] = chaves[0] with { Padrao = true };
        else if (chaves.Count > 1 && chaves.Count(c => c.Padrao) != 1)
            throw ValidationExceptionFactory.Create("chavesPix", chaves.Any(c => c.Padrao)
                ? "Só uma chave Pix pode ser a padrão."
                : ControleFinanceiro.Domain.Cadastros.Pessoas.Pessoa.MensagemChavePadraoObrigatoria);

        return chaves.ToArray();
    }

    private static string Normalizar(string? texto) =>
        CorrespondenciaTexto.Normalizar(texto ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal);

    private static object DescreverChavesPix(PessoaDetalheResponse pessoa) =>
        pessoa.ChavesPix.Select(c => new { tipo = c.Tipo.ToString(), chave = c.Chave, padrao = c.Padrao }).ToArray();
    private async Task<string> DefinirAtivacaoAsync(ArgumentosFerramenta args, bool ativo, CancellationToken ct)
    {
        var pessoa = await pessoas.DefinirAtivacaoAsync(args.IdObrigatorio("pessoaId"), ativo, ct);
        return pessoa is null
            ? RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.")
            : RespostaFerramenta.Sucesso($"Pessoa '{pessoa.Nome}' {(ativo ? "ativada" : "arquivada")} com sucesso.", new { pessoaId = pessoa.Id });
    }
}
