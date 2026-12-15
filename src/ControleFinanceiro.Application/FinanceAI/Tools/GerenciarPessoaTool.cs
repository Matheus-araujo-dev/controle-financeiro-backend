using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Adaptador do agente para o cadastro de pessoas: converte os argumentos e delega ao
/// <see cref="PessoaAppService"/> (mesmas regras da tela, sem cópia no agente — ARQ-01).
/// </summary>
public sealed class GerenciarPessoaTool(PessoaAppService pessoas, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_pessoa";
    public string Description => "Gerencia pessoas (fornecedores, clientes, responsáveis): criar, atualizar, ativar, inativar ou excluir (só sem nenhum vínculo; com vínculo, inative). Para buscar pessoas, use listar_pessoas.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":                      { "type": "string",  "enum": ["criar", "atualizar", "ativar", "inativar", "excluir"], "description": "Ação a executar. Excluir só funciona sem nenhum vínculo (lançamentos etc.); com vínculo, use inativar." },
            "pessoaId":                  { "type": "string",  "description": "ID ou nome exato da pessoa (obrigatório para atualizar/ativar/inativar/excluir)" },
            "nome":                      { "type": "string",  "description": "Nome da pessoa" },
            "tipoPessoa":                { "type": "string",  "enum": ["fisica", "juridica"], "description": "Tipo: fisica ou juridica (padrão: fisica)" },
            "cpfCnpj":                   { "type": "string",  "description": "CPF ou CNPJ (opcional)" },
            "email":                     { "type": "string",  "description": "E-mail (opcional)" },
            "telefone":                  { "type": "string",  "description": "Telefone (opcional)" },
            "observacao":                { "type": "string",  "description": "Observação (opcional)" },
            "ativo":                     { "type": "boolean", "description": "Se está ativo (padrão: true)" },
            "ehPagador":                 { "type": "boolean", "description": "Se paga contas da família (padrão: false). Membro da família = ehPagador e ehRecebedor true; fornecedor/loja/cliente = só um dos dois." },
            "ehRecebedor":               { "type": "boolean", "description": "Se recebe pagamentos, como fornecedor ou loja (padrão: true)" },
            "contaGerencialDespesaId":   { "type": "string",  "description": "Categoria padrão de despesa (opcional)" },
            "contaGerencialReceitaId":   { "type": "string",  "description": "Categoria padrão de receita (opcional)" }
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
            "inativar" => await DefinirAtivacaoAsync(args, false, cancellationToken),
            "excluir" => await ExcluirAsync(args, cancellationToken),
            _ => RespostaFerramenta.AcaoInvalida("criar", "atualizar", "ativar", "inativar", "excluir")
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
            [],
            // PRD-04: sem indicação, a pessoa é fornecedor (só recebedor), não membro da família.
            args.Booleano("ehPagador") ?? false,
            args.Booleano("ehRecebedor") ?? true,
            args.Id("contaGerencialDespesaId"),
            args.Id("contaGerencialReceitaId")), ct);

        if (args.Booleano("ativo") == false)
            pessoa = await pessoas.DefinirAtivacaoAsync(pessoa.Id, false, ct) ?? pessoa;

        return RespostaFerramenta.Sucesso($"Pessoa '{pessoa.Nome}' criada com sucesso.", new { pessoaId = pessoa.Id });
    }

    private async Task<string> AtualizarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("pessoaId");
        var atual = await pessoas.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.");

        // Campos não informados mantêm o valor atual (inclusive as chaves Pix).
        var pessoa = await pessoas.AtualizarAsync(id, new AtualizarPessoaRequest(
            args.Texto("nome") ?? atual.Nome,
            args.Opcao<PessoaTipo>("tipoPessoa") ?? atual.TipoPessoa,
            args.Texto("cpfCnpj") ?? atual.CpfCnpj,
            args.Texto("email") ?? atual.Email,
            args.Texto("telefone") ?? atual.Telefone,
            args.Texto("observacao") ?? atual.Observacao,
            atual.ChavesPix.Select(c => new PessoaChavePixRequest(c.Tipo, c.Chave)).ToArray(),
            args.Booleano("ehPagador") ?? atual.EhPagador,
            args.Booleano("ehRecebedor") ?? atual.EhRecebedor,
            args.Id("contaGerencialDespesaId") ?? atual.ContaGerencialDespesaId,
            args.Id("contaGerencialReceitaId") ?? atual.ContaGerencialReceitaId), ct);

        if (pessoa is not null && args.Booleano("ativo") is { } ativo && ativo != pessoa.Ativo)
            pessoa = await pessoas.DefinirAtivacaoAsync(id, ativo, ct);

        return pessoa is null
            ? RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.")
            : RespostaFerramenta.Sucesso($"Pessoa '{pessoa.Nome}' atualizada com sucesso.", new { pessoaId = pessoa.Id });
    }

    private async Task<string> ExcluirAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("pessoaId");
        var atual = await pessoas.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.");

        // Mesma trava da tela: o serviço recusa com a lista de vínculos quando há algum.
        await pessoas.ExcluirAsync(id, ct);
        return RespostaFerramenta.Sucesso($"Pessoa '{atual.Nome}' excluída com sucesso.", new { pessoaId = id });
    }

    private async Task<string> DefinirAtivacaoAsync(ArgumentosFerramenta args, bool ativo, CancellationToken ct)
    {
        var pessoa = await pessoas.DefinirAtivacaoAsync(args.IdObrigatorio("pessoaId"), ativo, ct);
        return pessoa is null
            ? RespostaFerramenta.NaoEncontrado("pessoaId", "Pessoa não encontrada.")
            : RespostaFerramenta.Sucesso($"Pessoa '{pessoa.Nome}' {(ativo ? "ativada" : "inativada")} com sucesso.", new { pessoaId = pessoa.Id });
    }
}
