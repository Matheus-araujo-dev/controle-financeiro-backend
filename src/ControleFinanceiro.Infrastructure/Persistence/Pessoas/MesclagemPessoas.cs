using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Validation;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Infrastructure.Persistence.Pessoas;

/// <summary>
/// Troca as referências de uma pessoa (origem) por outra (destino) carregando cada registro e
/// alterando a propriedade pelo change tracker: as mudanças entram na auditoria com a origem da
/// operação e respeitam o filtro de tenant. Vínculos guardados em JSON (recorrência, conciliação,
/// memória de estabelecimento) têm o id trocado no texto.
/// </summary>
public sealed class MesclagemPessoas(AppDbContext db) : IMesclagemPessoas
{
    public async Task<ContagemVinculosPessoa> ContarAsync(Guid pessoaId, CancellationToken cancellationToken)
    {
        var id = pessoaId;
        var texto = id.ToString();
        return new ContagemVinculosPessoa(
            await db.ContasPagar.CountAsync(x => x.RecebedorId == id || x.PagadorId == id, cancellationToken),
            await db.ContasReceber.CountAsync(x => x.PagadorId == id || x.RecebedorId == id, cancellationToken),
            await db.ParticipantesConta.CountAsync(x => x.PessoaId == id, cancellationToken),
            await db.RegrasRecorrencia.CountAsync(x => x.TemplateJson.Contains(texto), cancellationToken),
            await db.Planos.CountAsync(x => x.RecebedorId == id, cancellationToken),
            await db.ComprasPlanejadas.CountAsync(x => x.PagadorId == id, cancellationToken),
            await db.ItensImportadosWhatsapp.CountAsync(x => x.PagadorId == id, cancellationToken),
            await db.ContasGerenciais.CountAsync(x => x.MembroPadraoId == id, cancellationToken),
            await db.Cartoes.CountAsync(x => x.RecebedorPadraoFaturaId == id || x.PagadorPadraoId == id, cancellationToken),
            await db.ItensConciliacao.CountAsync(
                x => (x.RascunhoJson != null && x.RascunhoJson.Contains(texto)) ||
                     (x.SugestaoJson != null && x.SugestaoJson.Contains(texto)), cancellationToken),
            await db.MemoriasEstabelecimento.CountAsync(x => x.PreferenciasJson.Contains(texto), cancellationToken),
            await db.PessoasChavesPix.CountAsync(x => x.PessoaId == id, cancellationToken));
    }

    public async Task MoverVinculosAsync(Guid origemId, Guid destinoId, CancellationToken cancellationToken)
    {
        var o = origemId;
        var origemTexto = o.ToString();
        var destinoTexto = destinoId.ToString();

        foreach (var c in await db.ContasPagar.Where(x => x.RecebedorId == o || x.PagadorId == o).ToListAsync(cancellationToken))
        {
            Trocar(c, nameof(c.RecebedorId), o, destinoId);
            Trocar(c, nameof(c.PagadorId), o, destinoId);
        }

        foreach (var c in await db.ContasReceber.Where(x => x.PagadorId == o || x.RecebedorId == o).ToListAsync(cancellationToken))
        {
            Trocar(c, nameof(c.PagadorId), o, destinoId);
            Trocar(c, nameof(c.RecebedorId), o, destinoId);
        }

        var participacoes = await db.ParticipantesConta.Where(x => x.PessoaId == o).ToListAsync(cancellationToken);
        foreach (var p in participacoes)
        {
            var conflito = await db.ParticipantesConta.AnyAsync(
                x => x.PessoaId == destinoId &&
                     ((p.ContaPagarId != null && x.ContaPagarId == p.ContaPagarId) ||
                      (p.ContaReceberId != null && x.ContaReceberId == p.ContaReceberId)),
                cancellationToken);
            if (conflito)
                throw ValidationExceptionFactory.Create("DestinoId",
                    "As duas pessoas participam da mesma conta dividida; ajuste a divisão antes de mesclar.");
            Trocar(p, nameof(p.PessoaId), o, destinoId);
        }

        foreach (var p in await db.Planos.Where(x => x.RecebedorId == o).ToListAsync(cancellationToken))
            Trocar(p, nameof(p.RecebedorId), o, destinoId);
        foreach (var c in await db.ComprasPlanejadas.Where(x => x.PagadorId == o).ToListAsync(cancellationToken))
            Trocar(c, nameof(c.PagadorId), o, destinoId);
        foreach (var i in await db.ItensImportadosWhatsapp.Where(x => x.PagadorId == o).ToListAsync(cancellationToken))
            Trocar(i, nameof(i.PagadorId), o, destinoId);
        foreach (var c in await db.ContasGerenciais.Where(x => x.MembroPadraoId == o).ToListAsync(cancellationToken))
            Trocar(c, nameof(c.MembroPadraoId), o, destinoId);
        foreach (var c in await db.Cartoes.Where(x => x.RecebedorPadraoFaturaId == o || x.PagadorPadraoId == o).ToListAsync(cancellationToken))
        {
            Trocar(c, nameof(c.RecebedorPadraoFaturaId), o, destinoId);
            Trocar(c, nameof(c.PagadorPadraoId), o, destinoId);
        }

        foreach (var r in await db.RegrasRecorrencia.Where(x => x.TemplateJson.Contains(origemTexto)).ToListAsync(cancellationToken))
            TrocarTexto(r, nameof(r.TemplateJson), origemTexto, destinoTexto);
        foreach (var i in await db.ItensConciliacao
                     .Where(x => (x.RascunhoJson != null && x.RascunhoJson.Contains(origemTexto)) ||
                                 (x.SugestaoJson != null && x.SugestaoJson.Contains(origemTexto)))
                     .ToListAsync(cancellationToken))
        {
            TrocarTexto(i, nameof(i.RascunhoJson), origemTexto, destinoTexto);
            TrocarTexto(i, nameof(i.SugestaoJson), origemTexto, destinoTexto);
        }

        foreach (var m in await db.MemoriasEstabelecimento.Where(x => x.PreferenciasJson.Contains(origemTexto)).ToListAsync(cancellationToken))
            TrocarTexto(m, nameof(m.PreferenciasJson), origemTexto, destinoTexto);

        // Chaves Pix: as que o destino ainda não tem passam para ele (sem virar a padrão dele se ele já tiver uma).
        var chavesDestino = await db.PessoasChavesPix.Where(x => x.PessoaId == destinoId).ToListAsync(cancellationToken);
        var destinoTemPadrao = chavesDestino.Any(x => x.Padrao) || chavesDestino.Count == 1;
        foreach (var chave in await db.PessoasChavesPix.Where(x => x.PessoaId == o).ToListAsync(cancellationToken))
        {
            if (chavesDestino.Any(x => x.Tipo == chave.Tipo && x.Chave == chave.Chave))
            {
                db.PessoasChavesPix.Remove(chave);
                continue;
            }

            Trocar(chave, nameof(chave.PessoaId), o, destinoId);
            if (destinoTemPadrao && chave.Padrao)
                db.Entry(chave).Property(nameof(chave.Padrao)).CurrentValue = false;
        }
    }

    private void Trocar(object entidade, string propriedade, Guid origem, Guid destino)
    {
        var p = db.Entry(entidade).Property(propriedade);
        if (p.CurrentValue is Guid atual && atual == origem)
            p.CurrentValue = destino;
    }

    private void TrocarTexto(object entidade, string propriedade, string origem, string destino)
    {
        var p = db.Entry(entidade).Property(propriedade);
        if (p.CurrentValue is string atual && atual.Contains(origem, StringComparison.OrdinalIgnoreCase))
            p.CurrentValue = atual.Replace(origem, destino, StringComparison.OrdinalIgnoreCase);
    }
}
