using System.Text.Json;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Cadastros.Pessoas;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Lista pessoas pelos mesmos filtros da tela de Pessoas (PessoaAppService),
/// mostrando o cadastro completo: documento, e-mail, telefone, observação,
/// papéis (pagador/recebedor), categorias padrão e chaves Pix.
/// </summary>
public sealed class ListarPessoasTool(PessoaAppService pessoas, PessoaAvulsaAppService avulsas, IAppDbContext db, IClock clock) : IFinanceTool
{
    public string Name => "listar_pessoas";
    public string Description => "Busca pessoas cadastradas (membros, fornecedores e clientes) com os filtros da tela: nome/busca, tipo (fisica/juridica), ativo, pagador/recebedor, documento, e-mail e telefone, com paginação, mostrando o cadastro completo como na tela: documento, e-mail, telefone, observação, papel (pagador, recebedor ou ambos), categorias padrão (contas gerenciais de despesa/receita, com id e nome), chave Pix padrão (chavePixPadrao, a que a tela copia em 'Copiar Pix') e todas as chaves Pix. Cada pessoa traz status (cadastrada, avulsa ou arquivada): avulsas ficam fora da lista sem busca, mas aparecem quando há busca/nome (marcadas como avulsa) ou com status=avulsa. modo=sugestoes_promocao lista avulsas usadas com frequência (3+ contas em 90 dias); modo=candidatas_arquivamento lista pessoas sem conta em 12 meses, sem recorrência ativa, sem chave Pix e fora da família. Nas ferramentas de lançamento basta informar o nome; use esta para ver ou conferir o cadastro de uma pessoa.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "nome": { "type": "string", "description": "Filtro parcial por nome (opcional)." },
            "busca": { "type": "string", "description": "Busca parcial em nome, documento e e-mail." },
            "tipo": { "type": "string", "enum": ["fisica", "juridica"], "description": "Tipo de pessoa." },
            "ativo": { "type": "boolean", "description": "true = só ativas (padrão; cadastradas e avulsas), false = só inativas (arquivadas)." },
            "status": { "type": "string", "enum": ["cadastrada", "avulsa", "arquivada"], "description": "Filtra por situação (substitui ativo/incluirInativos)." },
            "incluirAvulsas": { "type": "boolean", "description": "Mostrar avulsas mesmo sem busca. Padrão: só quando há busca ou nome." },
            "modo": { "type": "string", "enum": ["lista", "sugestoes_promocao", "candidatas_arquivamento"], "description": "lista (padrão), sugestoes_promocao (avulsas para promover) ou candidatas_arquivamento (para arquivar em lote com gerenciar_pessoa acao=arquivar)." },
            "incluirInativos": { "type": "boolean", "description": "true = ativas e inativas." },
            "ehPagador": { "type": "boolean", "description": "Filtrar por papel pagador." },
            "ehRecebedor": { "type": "boolean", "description": "Filtrar por papel recebedor." },
            "documento": { "type": "string", "description": "Filtro parcial por CPF/CNPJ." },
            "email": { "type": "string", "description": "Filtro parcial por e-mail." },
            "telefone": { "type": "string", "description": "Filtro parcial por telefone." },
            "pagina": { "type": "integer", "description": "Página (a partir de 1, padrão 1)." },
            "limite": { "type": "integer", "description": "Registros por página (1-1000, padrão 200)." }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        switch (args.Texto("modo"))
        {
            case "sugestoes_promocao":
                var sugestoes = await avulsas.ListarSugestoesPromocaoAsync(cancellationToken);
                return JsonSerializer.Serialize(new
                {
                    total = sugestoes.Count,
                    regra = "Avulsa com 3+ contas nos últimos 90 dias. Dispensada (gerenciar_pessoa acao=dispensar_sugestao), só volta após 90 dias E 3 novas contas.",
                    pessoas = sugestoes.Select(x => new { id = x.Id, nome = x.Nome, contasUltimos90Dias = x.ContasUltimos90Dias, totalContas = x.TotalContas })
                });
            case "candidatas_arquivamento":
                var candidatas = await avulsas.ListarCandidatasArquivamentoAsync(cancellationToken);
                return JsonSerializer.Serialize(new
                {
                    total = candidatas.Count,
                    criterio = "Sem conta nos últimos 12 meses (nem vencimento futuro), sem recorrência ativa, sem chave Pix e fora da família.",
                    pessoas = candidatas.Select(x => new { id = x.Id, nome = x.Nome, status = x.Status.ToString().ToLowerInvariant(), ultimaContaEm = x.UltimaContaEm, totalContas = x.TotalContas })
                });
        }

        var incluirInativos = args.Booleano("incluirInativos") ?? false;
        var busca = args.Texto("busca") ?? args.Texto("nome");
        var status = args.Texto("status") switch
        {
            "cadastrada" => PessoaStatus.Cadastrada,
            "avulsa" => PessoaStatus.Avulsa,
            "arquivada" => PessoaStatus.Arquivada,
            _ => (PessoaStatus?)null
        };
        var resultado = await pessoas.ListarAsync(new PessoaListQueryRequest
        {
            Search = busca,
            TipoPessoa = args.Opcao<PessoaTipo>("tipo"),
            Status = status is { } st ? [st] : null,
            // Avulsas só aparecem com busca (marcadas) ou quando pedidas.
            IncluirAvulsas = args.Booleano("incluirAvulsas") ?? busca is not null,
            Ativo = status is not null || incluirInativos ? null : args.Booleano("ativo") ?? true,
            EhPagador = args.Booleano("ehPagador"),
            EhRecebedor = args.Booleano("ehRecebedor"),
            Documento = args.Texto("documento"),
            Email = args.Texto("email"),
            Telefone = args.Texto("telefone"),
            Page = args.Inteiro("pagina", 1) ?? 1,
            PageSize = args.Inteiro("limite", 1) ?? 200
        }, cancellationToken);

        // O resumo da tela não traz observação nem chaves Pix; completa o cadastro
        // dos itens da página (materializa e projeta em memória: enum.ToString()
        // dentro de projeção aninhada não traduz no PostgreSQL).
        var ids = resultado.Items.Select(p => p.Id).ToArray();
        var complementos = await db.Pessoas.AsNoTracking()
            .Include(p => p.ChavesPix)
            .Where(p => ids.Contains(p.Id))
            .ToListAsync(cancellationToken);
        var complementoPorId = complementos.ToDictionary(p => p.Id);

        return JsonSerializer.Serialize(new
        {
            total = resultado.TotalItems,
            exibindo = resultado.Items.Count,
            pagina = resultado.Page,
            limite = resultado.PageSize,
            totalPaginas = resultado.TotalPages,
            temProximaPagina = resultado.Page < resultado.TotalPages,
            resumo = new
            {
                total = resultado.Summary.Total,
                ativos = resultado.Summary.Ativos,
                inativos = resultado.Summary.Inativos,
                fisicas = resultado.Summary.Fisicas,
                juridicas = resultado.Summary.Juridicas,
                avulsas = resultado.Summary.Avulsas
            },
            pessoas = resultado.Items.Select(p => new
            {
                id = p.Id,
                nome = p.Nome,
                tipo = p.TipoPessoa.ToString(),
                cpfCnpj = p.CpfCnpj,
                email = p.Email,
                telefone = p.Telefone,
                observacao = complementoPorId.TryGetValue(p.Id, out var cadastro) ? cadastro.Observacao : null,
                ativo = p.Ativo,
                status = p.Status.ToString().ToLowerInvariant(),
                avulsa = p.Status == PessoaStatus.Avulsa ? true : (bool?)null,
                ehPagador = p.EhPagador,
                ehRecebedor = p.EhRecebedor,
                papel = (p.EhPagador, p.EhRecebedor) switch
                {
                    (true, true) => "ambos",
                    (true, false) => "pagador",
                    (false, true) => "recebedor",
                    _ => (string?)null
                },
                contaGerencialDespesaId = p.ContaGerencialDespesaId,
                contaGerencialDespesa = p.ContaGerencialDespesaNome,
                contaGerencialReceitaId = p.ContaGerencialReceitaId,
                contaGerencialReceita = p.ContaGerencialReceitaNome,
                chavePixPadrao = p.ChavePixPadrao is { } pix
                    ? new { tipo = pix.Tipo.ToString(), chave = pix.Chave, padrao = pix.Padrao }
                    : null,
                chavesPix = (complementoPorId.TryGetValue(p.Id, out var comChaves)
                        ? comChaves.ChavesPix
                        : Enumerable.Empty<ControleFinanceiro.Domain.Cadastros.Pessoas.PessoaChavePix>())
                    .Select(c => new { tipo = c.Tipo.ToString(), chave = c.Chave, padrao = c.Padrao }).ToArray()
            })
        });
    }
}
