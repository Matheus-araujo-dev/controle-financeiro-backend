using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Dashboard;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Contracts.Financeiro.Movimentacoes;
using ControleFinanceiro.Domain.FinanceAI;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Agenda, pendências e alertas (telas Agenda/Pendências/Notificações): a agenda usa a
/// central de previsão do dashboard (mesmo serviço da tela); pendências juntam vencidos/
/// próximos a pagar e a receber e importações do WhatsApp aguardando revisão; alertas
/// devolvem a configuração de notificações (leitura).
/// </summary>
public sealed class BuscarAgendaTool(
    IDashboardCentralPrevisaoService previsao,
    IAppDbContext db,
    IClock clock) : IFinanceTool
{
    public string Name => "buscar_agenda";
    public string Description => "Agenda de vencimentos, pendências e configuração de alertas, como nas telas. modo=agenda: calendário do mês/janela com itens previstos e realizados por dia (central de previsão). modo=pendencias: vencidos e próximos a pagar/a receber + importações do WhatsApp aguardando revisão. modo=alertas: configuração atual de notificações por e-mail/push (somente leitura).";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "modo": { "type": "string", "enum": ["agenda", "pendencias", "alertas"], "description": "O que consultar (padrão: agenda)" },
            "mes": { "type": "integer", "description": "agenda: mês (1-12); padrão: mês atual" },
            "ano": { "type": "integer", "description": "agenda: ano; padrão: ano atual" },
            "dias": { "type": "integer", "description": "pendencias: horizonte em dias a partir de hoje (padrão 30, inclui vencidos). agenda sem mes/ano: janela em dias." },
            "limite": { "type": "integer", "description": "Máximo de itens listados (1-1000, padrão 100)" }
          },
          "required": []
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var hoje = DataReferencia.Hoje(clock);
        var args = ArgumentosFerramenta.De(inputJson, hoje);
        var modo = (args.Texto("modo") ?? "agenda").Trim().ToLowerInvariant();
        var limite = Math.Clamp(args.Inteiro("limite", 1) ?? 100, 1, LeituraLancamentosAgente.LimiteMaximoPagina);

        return modo switch
        {
            "agenda" => await AgendaAsync(args, hoje, limite, cancellationToken),
            "pendencias" or "pendências" => await PendenciasAsync(args, hoje, limite, cancellationToken),
            "alertas" => await AlertasAsync(context, cancellationToken),
            _ => throw new ArgumentException($"modo '{modo}' inválido. Use: agenda, pendencias ou alertas.")
        };
    }

    // A configuração é do usuário do contexto da ferramenta (chat/WhatsApp/MCP), não do
    // HttpContext: nos canais sem requisição HTTP o ICurrentUser não tem usuário e o
    // NotificacaoAppService lançaria. Sem configuração salva, devolve os padrões do
    // domínio, como a tela. Por API key o UsuarioId é o da chave: não há configuração
    // pessoal associada e a resposta é só o padrão (nenhum dado pessoal vaza).
    private async Task<string> AlertasAsync(ToolContext context, CancellationToken ct)
    {
        var cfg = await db.ConfiguracoesNotificacao.AsNoTracking()
            .FirstOrDefaultAsync(c => c.UsuarioId == context.UsuarioId, ct)
            ?? ConfiguracaoNotificacao.CriarPadrao(context.FamiliaId, context.UsuarioId);

        return AgenteJson.Serializar(new
        {
            modo = "alertas",
            configuracao = new
            {
                emailAtivo = cfg.EmailAtivo,
                emailDestinatario = cfg.EmailDestinatario,
                emailVencimento = cfg.EmailVencimento,
                emailDiasAntecedencia = cfg.EmailDiasAntecedencia,
                emailLimiteCategoria = cfg.EmailLimiteCategoria,
                pushAtivo = cfg.PushAtivo,
                pushVencimento = cfg.PushVencimento,
                pushDiasAntecedencia = cfg.PushDiasAntecedencia,
                pushLimiteCategoria = cfg.PushLimiteCategoria
            },
            observacao = "Somente leitura pelo agente; alterar e-mail/push é na tela de Notificações."
        });
    }

    private async Task<string> AgendaAsync(ArgumentosFerramenta args, DateOnly hoje, int limite, CancellationToken ct)
    {
        var (mes, ano) = args.MesAno(hoje);
        var itens = await previsao.ObterCentralPrevisaoItensAsync(new DashboardCentralPrevisaoItensQueryRequest
        {
            MesReferencia = $"{ano:D4}-{mes:D2}",
            Dias = DateTime.DaysInMonth(ano, mes)
        }, ct);

        var porDia = itens.Itens
            .GroupBy(i => i.Data)
            .OrderBy(g => g.Key)
            .Select(g => new
            {
                data = g.Key.ToString("dd/MM/yyyy"),
                totalEntradas = g.Where(i => i.TipoMovimentacao == TipoMovimentacaoResponse.Entrada).Sum(i => i.Valor),
                totalSaidas = g.Where(i => i.TipoMovimentacao == TipoMovimentacaoResponse.Saida).Sum(i => i.Valor),
                itens = g.Count()
            })
            .ToList();

        return AgenteJson.Serializar(new
        {
            modo = "agenda",
            periodo = $"{mes:D2}/{ano}",
            totalItens = itens.Itens.Count,
            exibindo = Math.Min(itens.Itens.Count, limite),
            porDia,
            itens = itens.Itens.Take(limite).Select(i => new
            {
                data = i.Data.ToString("dd/MM/yyyy"),
                tipo = i.TipoMovimentacao.ToString(),
                origem = i.Origem.ToString(),
                status = i.Status.ToString(),
                descricao = i.Descricao,
                valor = i.Valor,
                pessoa = i.PessoaNome,
                responsavel = i.ResponsavelNome,
                categoria = i.ContaGerencialDescricao,
                referenciaId = i.ReferenciaId,
                tipoReferencia = i.TipoReferencia
            })
        });
    }

    private async Task<string> PendenciasAsync(ArgumentosFerramenta args, DateOnly hoje, int limite, CancellationToken ct)
    {
        var dias = Math.Clamp(args.Inteiro("dias", 0) ?? 30, 0, 365);
        var ate = hoje.AddDays(dias);
        var statusAbertos = new[] { StatusConta.PendenteId, StatusConta.VencidaId, StatusConta.ParcialId };

        var pagar = await db.ContasPagar.AsNoTracking()
            .Where(c => statusAbertos.Contains(c.StatusContaId) && c.DataVencimento <= ate)
            .OrderBy(c => c.DataVencimento)
            .Select(c => new
            {
                c.Id, c.Descricao, c.ValorLiquido, c.DataVencimento,
                Pessoa = db.Pessoas.Where(p => p.Id == c.RecebedorId).Select(p => p.Nome).FirstOrDefault(),
                Status = db.StatusContas.Where(s => s.Id == c.StatusContaId).Select(s => s.Nome).FirstOrDefault()
            })
            .ToListAsync(ct);
        var receber = await db.ContasReceber.AsNoTracking()
            .Where(c => statusAbertos.Contains(c.StatusContaId) && c.DataVencimento <= ate)
            .OrderBy(c => c.DataVencimento)
            .Select(c => new
            {
                c.Id, c.Descricao, c.ValorLiquido, c.DataVencimento,
                Pessoa = db.Pessoas.Where(p => p.Id == c.PagadorId).Select(p => p.Nome).FirstOrDefault(),
                Status = db.StatusContas.Where(s => s.Id == c.StatusContaId).Select(s => s.Nome).FirstOrDefault()
            })
            .ToListAsync(ct);
        var importacoesPendentes = await db.ImportacoesWhatsapp.AsNoTracking()
            .CountAsync(i => i.Status == StatusImportacaoWhatsapp.PendenteRevisao, ct);


        return JsonSerializer.Serialize(new
        {
            modo = "pendencias",
            horizonteDias = dias,
            aPagar = new
            {
                total = pagar.Count,
                vencidas = pagar.Count(c => c.DataVencimento < hoje),
                valorTotal = pagar.Sum(c => c.ValorLiquido),
                valorVencido = pagar.Where(c => c.DataVencimento < hoje).Sum(c => c.ValorLiquido),
                itens = pagar.Take(limite).Select(c => new
                {
                    tipo = "pagar", id = c.Id, descricao = c.Descricao, valor = c.ValorLiquido,
                    vencimento = c.DataVencimento.ToString("dd/MM/yyyy"), vencida = c.DataVencimento < hoje,
                    pessoa = c.Pessoa, status = c.Status
                })
            },
            aReceber = new
            {
                total = receber.Count,
                vencidas = receber.Count(c => c.DataVencimento < hoje),
                valorTotal = receber.Sum(c => c.ValorLiquido),
                valorVencido = receber.Where(c => c.DataVencimento < hoje).Sum(c => c.ValorLiquido),
                itens = receber.Take(limite).Select(c => new
                {
                    tipo = "receber", id = c.Id, descricao = c.Descricao, valor = c.ValorLiquido,
                    vencimento = c.DataVencimento.ToString("dd/MM/yyyy"), vencida = c.DataVencimento < hoje,
                    pessoa = c.Pessoa, status = c.Status
                })
            },
            importacoesWhatsappAguardandoRevisao = importacoesPendentes
        });
    }
}
