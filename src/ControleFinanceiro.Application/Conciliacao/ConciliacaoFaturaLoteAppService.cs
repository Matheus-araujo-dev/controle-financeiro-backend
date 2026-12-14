using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>
/// Confirmação em lote da revisão de fatura (R2-IMP-06): vincular, criar e ignorar misturados numa
/// requisição. A sessão é carregada uma vez; cada item roda na própria transação (um erro não desfaz
/// os anteriores nem impede os seguintes) e a resposta já traz a sessão atualizada.
/// </summary>
public sealed class ConciliacaoFaturaLoteAppService(IAppDbContext db, IAtomicOperation atomic, ConciliacaoFaturaAppService conciliacao,
    CriarItemFaturaAppService criacao, IClock clock, ILogger<ConciliacaoFaturaLoteAppService> logger)
{
    /// <summary>Teto por chamada: criação com recorrência ou reembolso em muitos itens alonga a requisição.</summary>
    public const int MaximoItens = 100;

    private const string ErroGenerico = "Não foi possível processar este item. Tente novamente.";

    public async Task<ProcessarLoteFaturaResponse?> ProcessarAsync(Guid faturaId, Guid id, ProcessarLoteFaturaRequest request, CancellationToken ct)
    {
        if (request.Itens is null || request.Itens.Count == 0) throw Erro("Nenhum item para processar.");
        if (request.Itens.Count > MaximoItens) throw Erro($"Envie no máximo {MaximoItens} itens por chamada.");
        if (request.Itens.Select(x => x.ItemId).Distinct().Count() != request.Itens.Count) throw Erro("Há itens repetidos no lote.");

        var contexto = new ContextoSessaoFatura(db, faturaId, id);
        if (!await contexto.CarregarAsync(ct)) return null;

        if (request.AceitarLeituraParcial && contexto.Sessao!.LeituraParcial && !contexto.Sessao.LeituraParcialAceitaEmUtc.HasValue)
        {
            contexto.Sessao.AceitarLeituraParcial(clock.UtcNow);
            await db.SaveChangesAsync(ct);
        }

        var resultados = new List<ResultadoItemLoteFaturaResponse>(request.Itens.Count);
        foreach (var item in request.Itens)
        {
            ct.ThrowIfCancellationRequested();
            resultados.Add(await ProcessarItemAsync(contexto, item, ct));
        }

        var sessao = await conciliacao.ObterAsync(faturaId, id, ct);
        return sessao is null ? null : new(resultados, sessao);
    }

    private async Task<ResultadoItemLoteFaturaResponse> ProcessarItemAsync(ContextoSessaoFatura contexto, ItemLoteFaturaRequest item, CancellationToken ct)
    {
        try
        {
            var encontrado = item.Acao switch
            {
                AcaoLoteFatura.Vincular when item.Vincular is not null
                    => await contexto.ExecutarAsync(atomic, () => conciliacao.VincularCoreAsync(contexto, item.ItemId, item.Vincular, ct), ct),
                AcaoLoteFatura.Criar when item.Criar is not null
                    => await criacao.CriarAsync(contexto, item.ItemId, item.Criar, ct),
                AcaoLoteFatura.Ignorar
                    => await contexto.ExecutarAsync(atomic, () => conciliacao.IgnorarCoreAsync(contexto, item.ItemId, ct), ct),
                AcaoLoteFatura.Vincular or AcaoLoteFatura.Criar => throw Erro($"Informe os dados de \"{item.Acao}\" para este item."),
                _ => throw Erro("Ação inválida. Use vincular, criar ou ignorar.")
            };
            return encontrado ? new(item.ItemId, true) : new(item.ItemId, false, "Item não encontrado nesta revisão.");
        }
        catch (ApplicationValidationException ex)
        {
            return new(item.ItemId, false, ex.Errors.SelectMany(e => e.Value).FirstOrDefault() ?? ex.Message);
        }
        catch (FaturaIndisponivelException ex)
        {
            return new(item.ItemId, false, ex.Message);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new(item.ItemId, false, "O registro foi modificado por outra operação. Recarregue os dados e tente novamente.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException && VemDoNegocio(ex))
        {
            return new(item.ItemId, false, ex is ArgumentException { ParamName: { } parametro } ? ex.Message.Replace($" (Parameter '{parametro}')", "") : ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Falha inesperada no item {ItemId} do lote da conciliação {ConciliacaoId}", item.ItemId, contexto.SessaoId);
            return new(item.ItemId, false, ErroGenerico);
        }
    }

    /// <summary>Só a exceção lançada por código do domínio ou da aplicação tem mensagem para o usuário.</summary>
    private static bool VemDoNegocio(Exception ex) =>
        ex.TargetSite?.DeclaringType?.Assembly.GetName().Name is { } nome
        && (nome == "ControleFinanceiro.Domain" || nome == "ControleFinanceiro.Application");

    private static Exception Erro(string message) => ValidationExceptionFactory.Create("Conciliacao", message);
}
