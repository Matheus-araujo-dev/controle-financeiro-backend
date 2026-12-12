using ControleFinanceiro.Domain.FinanceAI;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Common.Persistence;

public interface IFinanceAiDbContext : IUnitOfWork
{
    DbSet<AiConversa> AiConversas { get; }
    DbSet<AiMensagem> AiMensagens { get; }
    DbSet<WhatsappMensagemRecebida> WhatsappMensagensRecebidas { get; }
    DbSet<AiToolCall> AiToolCalls { get; }
    DbSet<ConfiguracaoLlm> ConfiguracoesLlm { get; }
    DbSet<MuseLlmSolicitacao> MuseLlmSolicitacoes { get; }
    DbSet<ConsumoLlmDiario> ConsumosLlmDiarios { get; }
    DbSet<ConfirmacaoAgente> ConfirmacoesAgente { get; }
}
