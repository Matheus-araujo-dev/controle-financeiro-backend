using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.Transferencias;
using ControleFinanceiro.Contracts.Financeiro.Movimentacoes;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Edita uma transferência entre contas (as duas movimentações juntas) pelo mesmo serviço da tela
/// (<see cref="TransferenciaAppService.EditarAsync"/>): data, valor, contas e observação.
/// Aceita o ID da transferência ou de qualquer uma das duas movimentações (saída/entrada).
/// </summary>
public sealed class EditarTransferenciaOperacao(
    ResolucaoCampos campos,
    IAppDbContext db,
    TransferenciaAppService transferencias) : IOperacaoAgente
{
    private static readonly string[] CamposAlteraveis = ["contaOrigem", "contaDestino", "valor", "data", "observacao"];

    public sealed record Comando(Guid TransferenciaId, EditarTransferenciaRequest Request);

    public string Nome => "editar_transferencia";

    public string Titulo => "Editar transferência";

    public string Descricao =>
        "Edita uma transferência entre contas já registrada: data, valor, conta de origem, conta de destino e observação " +
        "(as duas movimentações, saída e entrada, mudam juntas). Envie o ID (da transferência ou de qualquer uma das duas " +
        "movimentações) e SOMENTE os campos que mudam. Não vale para movimentações de contas a pagar/receber ou faturas " +
        "(use estornar_lancamento), nem para transferência cancelada, conciliada com extrato ou de mês fechado (a data antiga " +
        "e a nova precisam estar em meses abertos). Para achar o ID use buscar_transferencias ou buscar_movimentacoes.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("id", TipoCampo.Texto, "ID da transferência ou de uma das suas movimentações (saída ou entrada).", Obrigatorio: true),
        new("contaOrigem", TipoCampo.Referencia, "Nova conta bancária de onde o dinheiro sai."),
        new("contaDestino", TipoCampo.Referencia, "Nova conta bancária que recebe o dinheiro."),
        new("valor", TipoCampo.Numero, "Novo valor em reais (maior que zero)."),
        new("data", TipoCampo.Data, "Nova data da transferência."),
        new("observacao", TipoCampo.Texto, "Nova observação/descrição. Envie \"-\" para limpar.")
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();

        var transferenciaId = await ResolverTransferenciaAsync(plano, dados, cancellationToken);
        if (transferenciaId is null)
            return plano;

        var atual = await db.Transferencias.AsNoTracking()
            .Where(x => x.Id == transferenciaId.Value)
            .Select(x => new { x.ContaBancariaOrigemId, x.ContaBancariaDestinoId, x.Valor, x.DataTransferencia, x.Descricao })
            .SingleAsync(cancellationToken);

        plano.Definir("id", "Transferência", $"{Formato.Moeda(atual.Valor)} em {Formato.Data(atual.DataTransferencia)}",
            transferenciaId.Value, OrigemValor.Informado);

        var motivo = await EdicaoTransferenciaRegras.MotivoBloqueioAsync(db, transferenciaId, cancellationToken);
        if (motivo is not null)
        {
            plano.Pendente("id", motivo);
            return plano;
        }

        if (!CamposAlteraveis.Any(dados.Informado))
        {
            plano.Pendente("valor", "O que deve ser alterado? Informe data, valor, conta de origem, conta de destino ou observação.");
            return plano;
        }

        var origemId = atual.ContaBancariaOrigemId;
        if (dados.Texto("contaOrigem") is not null)
        {
            var origem = await campos.ResolverAsync(plano, dados, "contaOrigem", "De", TipoReferencia.ContaBancaria, null, cancellationToken);
            if (origem is not null)
                origemId = origem.Id;
        }

        var destinoId = atual.ContaBancariaDestinoId;
        if (dados.Texto("contaDestino") is not null)
        {
            var destino = await campos.ResolverAsync(plano, dados, "contaDestino", "Para", TipoReferencia.ContaBancaria, null, cancellationToken);
            if (destino is not null)
                destinoId = destino.Id;
        }

        if (plano.Pronto && origemId == destinoId)
            plano.Pendente("contaDestino", "A conta de destino deve ser diferente da conta de origem.");

        var valor = atual.Valor;
        if (dados.Informado("valor"))
        {
            var informado = dados.Decimal("valor");
            if (informado is null or <= 0)
                plano.Pendente("valor", "O valor deve ser maior que zero.");
            else
            {
                valor = informado.Value;
                plano.Definir("valor", "Valor", Formato.Moeda(valor), valor, OrigemValor.Informado);
            }
        }

        var data = atual.DataTransferencia;
        if (dados.Data("data") is { } novaData)
        {
            data = novaData;
            plano.Definir("data", "Data", Formato.Data(data), data, OrigemValor.Informado);
        }

        var observacao = atual.Descricao;
        if (dados.Texto("observacao") is { } texto)
        {
            observacao = texto == "-" ? null : texto;
            if (observacao is { Length: > 500 })
                plano.Pendente("observacao", $"A observação deve ter no máximo 500 caracteres.");
            else
                plano.Definir("observacao", "Observação", observacao ?? "(sem observação)", observacao, OrigemValor.Informado);
        }

        plano.AdicionarPendencias(dados.ErrosFormato);
        if (plano.Pronto)
            plano.Comando = new Comando(transferenciaId.Value,
                new EditarTransferenciaRequest(data, valor, origemId, destinoId, observacao));

        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var comando = (Comando)plano.Comando!;
        var transferencia = await transferencias.EditarAsync(comando.TransferenciaId, comando.Request, cancellationToken);
        return new
        {
            id = transferencia.Id,
            de = transferencia.OrigemNome,
            para = transferencia.DestinoNome,
            valor = transferencia.Valor,
            data = transferencia.DataTransferencia,
            observacao = transferencia.Descricao
        };
    }

    private async Task<Guid?> ResolverTransferenciaAsync(PlanoOperacao plano, DadosOperacao dados, CancellationToken cancellationToken)
    {
        var texto = dados.Texto("id");
        if (texto is null || !Guid.TryParse(texto, out var id))
        {
            plano.Pendente("id", "Informe o ID da transferência (ou de uma das suas movimentações). Use buscar_transferencias para encontrá-lo.");
            return null;
        }

        if (await db.Transferencias.AsNoTracking().AnyAsync(x => x.Id == id, cancellationToken))
            return id;

        var movimentacao = await db.MovimentacoesFinanceiras.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new { x.TransferenciaId })
            .SingleOrDefaultAsync(cancellationToken);

        if (movimentacao is null)
        {
            plano.Pendente("id", "Transferência ou movimentação não encontrada. Use buscar_transferencias para achar o ID.");
            return null;
        }

        if (movimentacao.TransferenciaId is null)
        {
            plano.Pendente("id", EdicaoTransferenciaRegras.MensagemNaoTransferencia);
            return null;
        }

        return movimentacao.TransferenciaId;
    }
}
