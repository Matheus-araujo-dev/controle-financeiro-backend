using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.Fechamentos;
using ControleFinanceiro.Application.Financeiro.Transferencias;
using ControleFinanceiro.Domain.Conciliacao;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Cancela uma transferência entre contas (as duas movimentações juntas) pelo mesmo serviço do botão
/// "Cancelar transferência" da tela (<see cref="TransferenciaAppService.CancelarAsync"/>).
/// Aceita o ID da transferência ou de qualquer uma das duas movimentações.
/// </summary>
public sealed class CancelarTransferenciaOperacao(
    IAppDbContext db,
    TransferenciaAppService transferencias) : IOperacaoAgente
{
    public sealed record Comando(Guid TransferenciaId);

    public string Nome => "cancelar_transferencia";

    public string Titulo => "Cancelar transferência";

    public string Descricao =>
        "Cancela uma transferência entre contas: as duas movimentações (saída e entrada) ficam canceladas e saem do saldo. " +
        "Envie o ID da transferência ou de qualquer uma das duas movimentações. Não vale para transferência já cancelada, " +
        "conciliada com o extrato bancário (desfaça a conciliação do item antes) ou de mês fechado. " +
        "Para achar o ID use buscar_transferencias ou buscar_movimentacoes.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("id", TipoCampo.Texto, "ID da transferência ou de uma das suas movimentações (saída ou entrada).", Obrigatorio: true)
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var texto = dados.Texto("id");
        if (texto is null || !Guid.TryParse(texto, out var id))
        {
            plano.Pendente("id", "Informe o ID da transferência (ou de uma das suas movimentações). Use buscar_transferencias para encontrá-lo.");
            return plano;
        }

        Guid? transferenciaId = await db.Transferencias.AsNoTracking().AnyAsync(x => x.Id == id, cancellationToken)
            ? id
            : await db.MovimentacoesFinanceiras.AsNoTracking().Where(x => x.Id == id)
                .Select(x => x.TransferenciaId).SingleOrDefaultAsync(cancellationToken);
        if (transferenciaId is null)
        {
            plano.Pendente("id", "Transferência não encontrada. Use buscar_transferencias para achar o ID.");
            return plano;
        }

        var atual = await db.Transferencias.AsNoTracking()
            .Where(x => x.Id == transferenciaId.Value)
            .Select(x => new { x.Valor, x.DataTransferencia, x.Cancelada })
            .SingleAsync(cancellationToken);
        plano.Definir("id", "Transferência", $"{Formato.Moeda(atual.Valor)} em {Formato.Data(atual.DataTransferencia)}",
            transferenciaId.Value, OrigemValor.Informado);

        // Mesmas recusas do serviço, já no resumo (antes da confirmação).
        if (atual.Cancelada)
        {
            plano.Pendente("id", "Transferência já está cancelada.");
            return plano;
        }
        var pernas = await db.MovimentacoesFinanceiras.AsNoTracking()
            .Where(x => x.TransferenciaId == transferenciaId.Value).Select(x => x.Id).ToListAsync(cancellationToken);
        var conciliada = await db.ItensConciliacao.AsNoTracking()
            .AnyAsync(x => x.MovimentacaoVinculadaId.HasValue && pernas.Contains(x.MovimentacaoVinculadaId.Value)
                && x.StatusItem == StatusItemConciliacao.Conciliado, cancellationToken);
        if (conciliada)
        {
            plano.Pendente("id", TransferenciaAppService.MensagemConciliadaCancelamento);
            return plano;
        }
        var competencia = CompetenciaFechadaGuarda.Competencia(atual.DataTransferencia);
        if (await db.FechamentosMensais.AsNoTracking()
                .AnyAsync(x => x.Competencia == competencia && x.Status == Domain.Financeiro.StatusFechamentoMensal.Fechado, cancellationToken))
        {
            plano.Pendente("id", $"O mês {competencia} está fechado. Reabra o fechamento para incluir ou alterar lançamentos desse mês.");
            return plano;
        }

        plano.Comando = new Comando(transferenciaId.Value);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var comando = (Comando)plano.Comando!;
        var transferencia = await transferencias.CancelarAsync(comando.TransferenciaId, cancellationToken)
            ?? throw new InvalidOperationException("Transferência não encontrada.");
        return new
        {
            id = transferencia.Id,
            de = transferencia.OrigemNome,
            para = transferencia.DestinoNome,
            valor = transferencia.Valor,
            data = transferencia.DataTransferencia,
            cancelada = transferencia.Cancelada
        };
    }
}
