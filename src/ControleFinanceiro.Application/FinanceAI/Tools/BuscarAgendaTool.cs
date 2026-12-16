using ControleFinanceiro.Application.Dashboard;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.ImportacoesWhatsapp;
using ControleFinanceiro.Application.Notificacoes;
using ControleFinanceiro.Contracts.Dashboard;
using ControleFinanceiro.Contracts.ImportacoesWhatsapp;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Agenda e Pendências do dashboard: a mesma lista de pendências (<see cref="IDashboardResumoService.ListarPendenciasAsync"/>)
/// que alimenta os blocos Agenda, Pendências e os totais A pagar/A receber — inclusive a fatura sem conta
/// consolidada e sem duplicar compras do cartão. Alertas devolvem a configuração de notificações (leitura)
/// pelo mesmo serviço da tela.
/// </summary>
public sealed class BuscarAgendaTool(
    IDashboardResumoService resumo,
    IImportacaoWhatsappQueryService importacoes,
    NotificacaoAppService notificacoes,
    IClock clock) : IFinanceTool
{
    public string Name => "buscar_agenda";
    public string Description => "Agenda e pendências do dashboard (mesma lista dos blocos Agenda/Pendências e dos totais A pagar/A receber), e configuração de alertas. modo=agenda: pendências a vencer do mês de referência (vencidas à parte). modo=pendencias: vencidas e a vencer até hoje+dias, com totais, + importações do WhatsApp aguardando revisão. modo=alertas: configuração de notificações (somente leitura).";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "modo": { "type": "string", "enum": ["agenda", "pendencias", "alertas"], "description": "O que consultar (padrão: agenda)" },
            "mes": { "type": "integer", "description": "agenda: mês de referência (1-12); padrão: mês atual" },
            "ano": { "type": "integer", "description": "agenda: ano; padrão: ano atual" },
            "dias": { "type": "integer", "description": "pendencias: horizonte em dias a partir de hoje (padrão 30, 0-365; vencidas sempre entram)" },
            "contaBancariaIds": { "type": "array", "items": { "type": "string" }, "description": "Filtro de contas bancárias do dashboard (vazio = todas)" },
            "limite": { "type": "integer", "description": "Máximo de itens listados por grupo (1-1000, padrão 100)" }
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
        var contas = args.Lista("contaBancariaIds")?
            .Select(n => Guid.TryParse(n?.GetValue<string>(), out var id) ? id
                : throw new ArgumentException("contaBancariaIds deve conter IDs (GUID)."))
            .Distinct().ToArray();
        IReadOnlyCollection<Guid>? contaBancariaIds = contas is { Length: > 0 } ? contas : null;

        return modo switch
        {
            "agenda" => await AgendaAsync(args, hoje, limite, contaBancariaIds, cancellationToken),
            "pendencias" or "pendências" => await PendenciasAsync(args, hoje, limite, contaBancariaIds, cancellationToken),
            "alertas" => AgenteJson.Serializar(new
            {
                modo = "alertas",
                configuracao = await notificacoes.ObterConfiguracaoAsync(context.FamiliaId, context.UsuarioId, cancellationToken),
                observacao = "Somente leitura pelo agente; alterar e-mail/push é na tela de Notificações."
            }),
            _ => throw new ArgumentException($"modo '{modo}' inválido. Use: agenda, pendencias ou alertas.")
        };
    }

    private async Task<string> AgendaAsync(ArgumentosFerramenta args, DateOnly hoje, int limite,
        IReadOnlyCollection<Guid>? contaBancariaIds, CancellationToken ct)
    {
        var (mes, ano) = args.MesAno(hoje);
        var lista = await resumo.ListarPendenciasAsync(new DashboardResumoQueryRequest
        {
            MesReferencia = $"{ano:D4}-{mes:D2}",
            ContaBancariaIds = contaBancariaIds
        }, ct);

        return AgenteJson.Serializar(new
        {
            modo = "agenda",
            periodo = $"{mes:D2}/{ano}",
            totalItens = lista.AVencer.Count,
            valorTotal = lista.AVencer.Sum(i => i.Valor),
            exibindo = Math.Min(lista.AVencer.Count, limite),
            porDia = lista.AVencer.GroupBy(i => i.DataVencimento).OrderBy(g => g.Key).Select(g => new
            {
                data = g.Key.ToString("dd/MM/yyyy"),
                aPagar = g.Where(i => i.TipoLancamento != "ContaReceber").Sum(i => i.Valor),
                aReceber = g.Where(i => i.TipoLancamento == "ContaReceber").Sum(i => i.Valor),
                itens = g.Count()
            }),
            itens = lista.AVencer.Take(limite).Select(Item),
            vencidas = new { total = lista.Vencidas.Count, valor = lista.Vencidas.Sum(i => i.Valor) }
        });
    }

    private async Task<string> PendenciasAsync(ArgumentosFerramenta args, DateOnly hoje, int limite,
        IReadOnlyCollection<Guid>? contaBancariaIds, CancellationToken ct)
    {
        var dias = Math.Clamp(args.Inteiro("dias", 0) ?? 30, 0, 365);
        var lista = await resumo.ListarPendenciasAsync(new DashboardResumoQueryRequest
        {
            DataReferencia = hoje,
            DiasProjetados = dias,
            ContaBancariaIds = contaBancariaIds
        }, ct);
        var importacoesPendentes = await importacoes.ListarAsync(
            new ImportacaoWhatsappListQueryRequest { StatusCodigo = "PENDENTE_REVISAO", Page = 1, PageSize = 1 }, ct);

        object Grupo(bool receber)
        {
            var vencidas = lista.Vencidas.Where(i => (i.TipoLancamento == "ContaReceber") == receber).ToList();
            var aVencer = lista.AVencer.Where(i => (i.TipoLancamento == "ContaReceber") == receber).ToList();
            var todas = vencidas.Concat(aVencer).ToList();
            return new
            {
                total = todas.Count,
                vencidas = vencidas.Count,
                valorTotal = todas.Sum(i => i.Valor),
                valorVencido = vencidas.Sum(i => i.Valor),
                itens = todas.Take(limite).Select(Item)
            };
        }

        return AgenteJson.Serializar(new
        {
            modo = "pendencias",
            horizonteDias = dias,
            aPagar = Grupo(receber: false),
            aReceber = Grupo(receber: true),
            importacoesWhatsappAguardandoRevisao = importacoesPendentes.TotalItems
        });
    }

    private static object Item(DashboardContaResumoResponse i) => new
    {
        tipo = i.TipoLancamento == "ContaReceber" ? "receber" : "pagar",
        tipoLancamento = i.TipoLancamento,
        id = i.Id,
        descricao = i.Descricao,
        valor = i.Valor,
        vencimento = i.DataVencimento.ToString("dd/MM/yyyy"),
        vencida = i.StatusCodigo == "VENCIDA",
        pessoa = i.PessoaNome,
        status = i.StatusNome
    };
}
