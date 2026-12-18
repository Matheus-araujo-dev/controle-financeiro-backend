using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Common.Lote;

public static class StatusItemLote
{
    public const string Ok = "ok";
    public const string Recusado = "recusado";
    public const string Erro = "erro";
}

/// <summary>Resultado de um item do lote: ok, recusado (regra/validação) ou erro (falha inesperada).</summary>
public sealed record ItemLoteResultado(int Indice, string Status, Guid? Id, string? Motivo, string? Detalhe = null)
{
    public bool Ok => Status == StatusItemLote.Ok;
}

/// <summary>Relatório do lote: contagens e o resultado de cada item, na ordem enviada.</summary>
public sealed record ResultadoLote(Guid? OperacaoId, bool Simulado, bool Atomico, IReadOnlyList<ItemLoteResultado> Itens)
{
    public int Total => Itens.Count;
    public int Ok => Itens.Count(i => i.Status == StatusItemLote.Ok);
    public int Recusados => Itens.Count(i => i.Status == StatusItemLote.Recusado);
    public int Erros => Itens.Count(i => i.Status == StatusItemLote.Erro);
}

/// <summary>O que a ação de um item devolve: sucesso (com o id do registro) ou recusa com motivo.</summary>
public sealed record ResultadoItem(bool Ok, Guid? Id = null, string? Motivo = null, bool Erro = false, string? Detalhe = null)
{
    public static ResultadoItem Sucesso(Guid? id = null, string? detalhe = null) => new(true, id, Detalhe: detalhe);

    public static ResultadoItem Recusado(string motivo, Guid? id = null) => new(false, id, motivo);
}

/// <summary>
/// Executor genérico de lote (tela e agente/MCP): cada item chama a MESMA ação do AppService
/// usada na operação individual — nenhuma regra de negócio é duplicada aqui.
/// 1) Prévia: simula todos os itens numa transação desfeita no fim, com um savepoint por item
///    (um item inválido não contamina os demais); devolve ok/recusado por item.
/// 2) Execução: pula os itens recusados na prévia e grava cada item na sua própria transação
///    (um item que falha não aborta o lote) ou, com <c>atomico</c>, tudo numa transação só.
/// Tudo o que for gravado fica na mesma operação (<see cref="IOperacaoCorrente"/>), desfeita de uma vez.
/// </summary>
public sealed class ExecutorLote(
    IAppDbContext db,
    ISimulacaoEscrita simulacao,
    IPontoDeSalvamento pontoDeSalvamento,
    IAtomicOperation transacao,
    IOperacaoCorrente operacao,
    ILogger<ExecutorLote> logger)
{
    public const int MaximoItens = 500;

    public const string MotivoAtomicoRecusado = "Não executado: o lote é atômico e há item recusado na prévia.";

    public static void ValidarQuantidade(int quantidade)
    {
        if (quantidade == 0)
            throw ValidationExceptionFactory.Create("itens", "Informe ao menos um item no lote.");
        if (quantidade > MaximoItens)
            throw ValidationExceptionFactory.Create("itens", $"O lote aceita no máximo {MaximoItens} itens (recebidos {quantidade}).");
    }

    /// <summary>Só a prévia: nada é gravado.</summary>
    public Task<ResultadoLote> SimularAsync<T>(
        IReadOnlyList<T> itens,
        Func<T, CancellationToken, Task<ResultadoItem>> executar,
        bool atomico,
        CancellationToken cancellationToken) =>
        SimularOuExecutarAsync(itens, executar, simular: true, atomico, cancellationToken);

    public Task<ResultadoLote> ExecutarAsync<T>(
        IReadOnlyList<T> itens,
        Func<T, CancellationToken, Task<ResultadoItem>> executar,
        bool atomico,
        CancellationToken cancellationToken) =>
        SimularOuExecutarAsync(itens, executar, simular: false, atomico, cancellationToken);

    public async Task<ResultadoLote> SimularOuExecutarAsync<T>(
        IReadOnlyList<T> itens,
        Func<T, CancellationToken, Task<ResultadoItem>> executar,
        bool simular,
        bool atomico,
        CancellationToken cancellationToken)
    {
        ValidarQuantidade(itens.Count);

        IReadOnlyList<ItemLoteResultado> previa;
        // A prévia não pode entrar na operação: o rollback já a desfaz.
        using (operacao.Suspender())
        {
            previa = await simulacao.ExecutarSemGravarAsync(async () =>
            {
                var resultados = new List<ItemLoteResultado>(itens.Count);
                for (var i = 0; i < itens.Count; i++)
                {
                    var indice = i;
                    resultados.Add(await pontoDeSalvamento.ExecutarAsync(
                        () => ExecutarItemAsync(indice, itens[indice], executar, cancellationToken),
                        r => r.Ok,
                        cancellationToken));
                }

                return resultados;
            }, cancellationToken);
        }

        db.LimparChangeTracker();
        if (simular)
            return new ResultadoLote(null, true, atomico, previa);

        if (atomico && previa.Any(r => !r.Ok))
        {
            return new ResultadoLote(null, false, true, previa
                .Select(r => r.Ok ? r with { Status = StatusItemLote.Recusado, Motivo = MotivoAtomicoRecusado } : r)
                .ToList());
        }

        var operacaoId = operacao.Id ?? operacao.Iniciar();
        var resultado = atomico
            ? await ExecutarAtomicoAsync(itens, executar, cancellationToken)
            : await ExecutarIndependenteAsync(itens, previa, executar, cancellationToken);

        return new ResultadoLote(resultado.Any(r => r.Ok) ? operacaoId : null, false, atomico, resultado);
    }

    private async Task<IReadOnlyList<ItemLoteResultado>> ExecutarIndependenteAsync<T>(
        IReadOnlyList<T> itens,
        IReadOnlyList<ItemLoteResultado> previa,
        Func<T, CancellationToken, Task<ResultadoItem>> executar,
        CancellationToken cancellationToken)
    {
        var resultados = new List<ItemLoteResultado>(itens.Count);
        for (var i = 0; i < itens.Count; i++)
        {
            if (!previa[i].Ok)
            {
                resultados.Add(previa[i]);
                continue;
            }

            var indice = i;
            ItemLoteResultado resultado;
            try
            {
                resultado = await transacao.ExecutarAsync(async () =>
                {
                    var r = await ExecutarItemAsync(indice, itens[indice], executar, cancellationToken);
                    // Recusa na execução desfaz o que o item tenha gravado.
                    return r.Ok ? r : throw new ItemInterrompido(r);
                }, cancellationToken);
            }
            catch (ItemInterrompido interrompido)
            {
                resultado = interrompido.Resultado;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                resultado = Falha(indice, ex);
            }

            // Na execução, o que passou na prévia e falhou agora é "erro" (algo mudou entre as etapas).
            resultados.Add(resultado.Ok ? resultado : resultado with { Status = StatusItemLote.Erro });
            db.LimparChangeTracker();
        }

        return resultados;
    }

    private async Task<IReadOnlyList<ItemLoteResultado>> ExecutarAtomicoAsync<T>(
        IReadOnlyList<T> itens,
        Func<T, CancellationToken, Task<ResultadoItem>> executar,
        CancellationToken cancellationToken)
    {
        try
        {
            return await transacao.ExecutarAsync(async () =>
            {
                var resultados = new List<ItemLoteResultado>(itens.Count);
                for (var i = 0; i < itens.Count; i++)
                {
                    var r = await ExecutarItemAsync(i, itens[i], executar, cancellationToken);
                    if (!r.Ok)
                        throw new ItemInterrompido(r);
                    resultados.Add(r);
                    db.LimparChangeTracker();
                }

                return (IReadOnlyList<ItemLoteResultado>)resultados;
            }, cancellationToken);
        }
        catch (ItemInterrompido interrompido)
        {
            db.LimparChangeTracker();
            var falho = interrompido.Resultado;
            return Enumerable.Range(0, itens.Count)
                .Select(i => i == falho.Indice
                    ? falho with { Status = StatusItemLote.Erro }
                    : new ItemLoteResultado(i, StatusItemLote.Erro, null,
                        $"Desfeito: o lote é atômico e o item {falho.Indice + 1} falhou."))
                .ToList();
        }
    }

    private async Task<ItemLoteResultado> ExecutarItemAsync<T>(
        int indice,
        T item,
        Func<T, CancellationToken, Task<ResultadoItem>> executar,
        CancellationToken cancellationToken)
    {
        try
        {
            var r = await executar(item, cancellationToken);
            return r.Ok
                ? new ItemLoteResultado(indice, StatusItemLote.Ok, r.Id, null, r.Detalhe)
                : new ItemLoteResultado(indice, r.Erro ? StatusItemLote.Erro : StatusItemLote.Recusado, r.Id, r.Motivo ?? "Item recusado.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Falha(indice, ex);
        }
    }

    private ItemLoteResultado Falha(int indice, Exception ex)
    {
        switch (ex)
        {
            case ApplicationValidationException validacao:
                var primeira = validacao.Errors.SelectMany(e => e.Value).FirstOrDefault();
                return new ItemLoteResultado(indice, StatusItemLote.Recusado, null, primeira ?? validacao.Message);
            case KeyNotFoundException:
                return new ItemLoteResultado(indice, StatusItemLote.Recusado, null,
                    string.IsNullOrWhiteSpace(ex.Message) ? "Registro não encontrado." : ex.Message);
            case ForbiddenException or FaturaIndisponivelException or ContaDuplicadaException or ArgumentException or InvalidOperationException
                or FormatException:
                return new ItemLoteResultado(indice, StatusItemLote.Recusado, null, ex.Message);
            case DbUpdateConcurrencyException:
                return new ItemLoteResultado(indice, StatusItemLote.Erro, null,
                    "O registro foi alterado por outra pessoa ao mesmo tempo. Atualize e tente de novo.");
            default:
                if (ConflitoDeGravacaoConcorrente.Eh(ex))
                    return new ItemLoteResultado(indice, StatusItemLote.Erro, null, "Conflito com outra gravação simultânea. Tente de novo.");
                logger.LogWarning(ex, "Erro inesperado no item {Indice} do lote", indice);
                return new ItemLoteResultado(indice, StatusItemLote.Erro, null, "Erro inesperado ao processar o item.");
        }
    }

    private sealed class ItemInterrompido(ItemLoteResultado resultado) : Exception("Item do lote interrompido.")
    {
        public ItemLoteResultado Resultado { get; } = resultado;
    }
}
