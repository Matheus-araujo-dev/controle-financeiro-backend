using System.Text;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente;

public interface IResumoCadastroPrompt
{
    /// <summary>Bloco compacto com os nomes do cadastro, injetado no prompt do agente.</summary>
    Task<string> MontarAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Dá à LLM, sem gastar chamadas de ferramenta, os nomes que o usuário
/// costuma citar ("no Nubank", "conta do Itaú", "categoria mercado").
/// Usa o mesmo cache de referências das ferramentas da requisição.
/// </summary>
public sealed class ResumoCadastroPrompt(IReferenciaResolver referencias, IAppDbContext db) : IResumoCadastroPrompt
{
    public const int MaximoItensPorLista = 60;

    public async Task<string> MontarAsync(CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        sb.AppendLine("CADASTRO DA FAMÍLIA (nomes aceitos diretamente pelas ferramentas; IDs não são necessários):");

        var contas = await referencias.ListarAsync(TipoReferencia.ContaBancaria, cancellationToken);
        Linha(sb, "Contas bancárias", contas.Select(c => c.Nome));

        var cartoes = await db.Cartoes.AsNoTracking().Where(c => c.Ativo).OrderBy(c => c.Nome)
            .Select(c => new { c.Nome, c.DiaFechamentoFatura, c.DiaVencimentoFatura })
            .ToListAsync(cancellationToken);
        Linha(sb, "Cartões", cartoes.Select(c => $"{c.Nome} (fecha dia {c.DiaFechamentoFatura}, vence dia {c.DiaVencimentoFatura})"));

        var formas = await referencias.ListarAsync(TipoReferencia.FormaPagamento, cancellationToken);
        Linha(sb, "Formas de pagamento", formas.Select(f => f.Nome));

        var membros = await db.Pessoas.AsNoTracking().Where(p => p.Ativo && p.EhPagador && p.EhRecebedor && p.Status != ControleFinanceiro.Domain.Cadastros.Pessoas.StatusPessoa.Avulsa)
            .OrderBy(p => p.Nome).Select(p => p.Nome).ToListAsync(cancellationToken);
        Linha(sb, "Membros da família", membros);

        Linha(sb, "Categorias de despesa", (await referencias.ListarAsync(TipoReferencia.CategoriaDespesa, cancellationToken)).Select(c => c.Nome));
        Linha(sb, "Categorias de receita", (await referencias.ListarAsync(TipoReferencia.CategoriaReceita, cancellationToken)).Select(c => c.Nome));

        return sb.ToString().TrimEnd();
    }

    internal static void Linha(StringBuilder sb, string titulo, IEnumerable<string> nomes)
    {
        var lista = nomes.ToList();
        sb.Append("- ").Append(titulo).Append(": ");
        if (lista.Count == 0)
        {
            sb.AppendLine("(nenhum cadastrado)");
            return;
        }

        sb.Append(string.Join("; ", lista.Take(MaximoItensPorLista)));
        if (lista.Count > MaximoItensPorLista)
            sb.Append($"; … (+{lista.Count - MaximoItensPorLista}, use carregar_contexto)");
        sb.AppendLine();
    }
}
