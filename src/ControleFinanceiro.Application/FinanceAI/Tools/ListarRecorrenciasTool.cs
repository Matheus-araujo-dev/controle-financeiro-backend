using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Application.Financeiro.Reembolsos;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

public sealed class ListarRecorrenciasTool(IAppDbContext db, ConfiguracaoRecorrenciaAppService configuracao) : IFinanceTool
{
    public string Name => "listar_recorrencias";
    public string Description => "Lista as regras de recorrência (contas que se repetem todo mês). Mostra descrição, valor, tipo (pagar/receber), dia do vencimento, status (ativa/pausada/encerrada) e o horizonte de geração da família (meses à frente ou gerar todas). Inclui os códigos de pagamento por competência (aaaa-mm → Pix/boleto) das recorrências a pagar. Reembolsos recorrentes aparecem como itens a receber com categoria='ReembolsoRecorrente', a despesa de origem (recorrenciaDespesaId/Descricao) e as contas geradas; a despesa com reembolso traz reembolsoRecorrente. Editar: gerenciar_reembolso_recorrente; cancelar os futuros em aberto: cancelar_reembolso com o grupoReembolsoId. Verificador de saúde: recorrências cujo modelo não tem membro responsável (pagador da conta a pagar / recebedor da conta a receber) vêm com semResponsavel=true e entram em 'alertas' — as próximas ocorrências nasceriam sem responsável; corrija com alterar_lancamento numa ocorrência em aberto (pagador/recebedor, escopoRecorrencia='EstaEFuturas'). Pode filtrar por ativas ou tipo.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "apenasAtivas": { "type": "boolean", "description": "Se true, retorna apenas recorrências ativas (padrão true)" },
            "tipo":         { "type": "string", "enum": ["pagar", "receber"], "description": "Filtrar por tipo (opcional)" }
          }
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var apenasAtivas = input?["apenasAtivas"]?.GetValue<bool>() ?? true;
        var tipoStr = input?["tipo"]?.GetValue<string>();

        var query = db.RegrasRecorrencia.AsNoTracking().AsQueryable();

        if (apenasAtivas)
            query = query.Where(r => r.Ativa);

        if (tipoStr == "pagar")
            query = query.Where(r => r.TipoLancamento == TipoLancamentoRecorrencia.ContaPagar);
        else if (tipoStr == "receber")
            query = query.Where(r => r.TipoLancamento == TipoLancamentoRecorrencia.ContaReceber);

        var regras = await query
            .OrderBy(r => r.TipoLancamento)
            .ThenBy(r => r.DiaOrdemMensal)
            .ToListAsync(cancellationToken);

        var reembolsos = await ReembolsoRecorrenteVisao.ListarAsync(db, cancellationToken);
        var reembolsoPorRegra = reembolsos.ToDictionary(x => x.RegraId);

        var modelos = regras.ToDictionary(r => r.Id, r => ModeloRecorrencia.Ler(r.TemplateJson));
        var idsResponsaveis = regras.Select(r => modelos[r.Id]?.ResponsavelId(r.TipoLancamento))
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
        var nomesResponsaveis = await db.Pessoas.AsNoTracking().Where(p => idsResponsaveis.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Nome, cancellationToken);

        var resultado = regras.Select(r =>
        {
            var template = TryParseTemplate(r.TemplateJson);
            var responsavelId = modelos[r.Id]?.ResponsavelId(r.TipoLancamento);
            reembolsoPorRegra.TryGetValue(r.Id, out var reembolso);
            return (object)new
            {
                id = r.Id,
                tipo = r.TipoLancamento == TipoLancamentoRecorrencia.ContaPagar ? "Pagar" : "Receber",
                descricao = template.Descricao,
                valor = template.Valor,
                valorLiquido = modelos[r.Id]?.ValorLiquido,
                responsavel = responsavelId is { } rid ? nomesResponsaveis.GetValueOrDefault(rid) : null,
                semResponsavel = responsavelId is null,
                diaVencimento = r.DiaOrdemMensal,
                tipoDia = r.TipoDia == TipoDiaRecorrencia.DiaUtil ? "Dia útil" : "Dia fixo",
                dataInicio = r.DataInicio.ToString("dd/MM/yyyy"),
                dataFim = r.DataFim?.ToString("dd/MM/yyyy"),
                status = r.Encerrada ? "Encerrada" : r.Ativa ? "Ativa" : "Pausada",
                observacao = r.Observacao,
                codigosPagamentoPorCompetencia = r.CodigosPagamento.Count == 0 ? null : r.CodigosPagamento,
                reembolsoRecorrente = reembolso is null ? null : new
                {
                    grupoReembolsoId = reembolso.GrupoReembolsoId,
                    descricao = reembolso.Modelo.Descricao,
                    valor = reembolso.Modelo.ValorTotal,
                    diaVencimento = reembolso.Modelo.DiaVencimento
                }
            };
        }).ToList();

        // Reembolso recorrente: item a receber do mesmo mapa da tela, ligado à despesa de origem.
        if (tipoStr != "pagar")
        {
            resultado.AddRange(reembolsos
                .Where(x => !apenasAtivas || x.Ativa)
                .Select(x => (object)new
                {
                    id = x.GrupoReembolsoId,
                    tipo = "Receber",
                    categoria = ReembolsoRecorrenteVisao.ContaOrigemTipo,
                    grupoReembolsoId = x.GrupoReembolsoId,
                    descricao = x.Modelo.Descricao,
                    valor = x.Modelo.ValorTotal,
                    diaVencimento = x.Modelo.DiaVencimento,
                    tipoDia = "Dia fixo",
                    pagadores = x.Modelo.PagadoresNomes,
                    recebedor = x.Modelo.RecebedorNome,
                    dataInicio = x.DataInicio?.ToString("dd/MM/yyyy"),
                    dataFim = x.DataFim?.ToString("dd/MM/yyyy"),
                    status = x.Encerrada ? "Encerrada" : x.Ativa ? "Ativa" : "Pausada",
                    recorrenciaDespesaId = x.RegraId,
                    recorrenciaDespesaDescricao = x.DespesaDescricao,
                    proximaContaEmAbertoId = x.ProximaContaEmAbertoId,
                    ocorrencias = x.Ocorrencias.Select(o => new
                    {
                        contaReceberId = o.ContaReceberId,
                        vencimento = o.DataVencimento.ToString("dd/MM/yyyy"),
                        valor = o.Valor,
                        status = o.StatusNome
                    })
                }));
        }

        var alertas = regras
            .Where(r => !r.Encerrada && modelos[r.Id]?.ResponsavelId(r.TipoLancamento) is null)
            .Select(r => $"Recorrência '{modelos[r.Id]?.Descricao ?? r.Id.ToString()}' sem membro responsável: as próximas ocorrências nascem sem " +
                         (r.TipoLancamento == TipoLancamentoRecorrencia.ContaPagar ? "pagador" : "recebedor") +
                         ". Corrija numa ocorrência em aberto com escopoRecorrencia='EstaEFuturas'.")
            .ToArray();

        var horizonte = await configuracao.ObterAsync(context.FamiliaId, cancellationToken);
        return JsonSerializer.Serialize(new
        {
            total = resultado.Count,
            horizonte = new
            {
                mesesAFrente = horizonte.MesesAFrente,
                gerarTodas = horizonte.GerarTodas,
                horizonteAte = horizonte.HorizonteAte.ToString("yyyy-MM-dd"),
                limiteGeracaoManualAte = horizonte.LimiteGeracaoManualAte.ToString("yyyy-MM-dd")
            },
            alertas = alertas.Length == 0 ? null : alertas,
            recorrencias = resultado
        });
    }

    private static (string? Descricao, decimal Valor) TryParseTemplate(string templateJson)
    {
        try
        {
            var node = JsonNode.Parse(templateJson);
            var descricao = node?["Descricao"]?.GetValue<string>();
            var valor = node?["ValorOriginal"]?.GetValue<decimal>() ?? 0;
            return (descricao, valor);
        }
        catch
        {
            return (null, 0);
        }
    }
}
