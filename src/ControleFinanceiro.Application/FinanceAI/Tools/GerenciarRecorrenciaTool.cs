using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Recorrencias;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Adaptador do agente para regras de recorrência: delega ao <see cref="RecorrenciaAppService"/>
/// e ao <see cref="ConfiguracaoRecorrenciaAppService"/> (ARQ-01), os mesmos da tela/API —
/// pausar cancela as ocorrências futuras não pagas, retomar as regenera, encerrar aceita
/// data fim escolhida, gerar ocorrências usa o teto de geração manual e o horizonte da
/// família (meses à frente ou "gerar todas") é o da tela de recorrências.
/// </summary>
public sealed class GerenciarRecorrenciaTool(
    RecorrenciaAppService recorrencias,
    ConfiguracaoRecorrenciaAppService configuracao,
    IClock clock,
    ControleFinanceiro.Application.Common.Lixeira.ExclusaoLancamentoService? exclusoes = null) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    public string Name => "gerenciar_recorrencia";
    public string Description => "Gerencia regras de recorrência: pausar, retomar, encerrar (com dataFim escolhível; sem dataFim encerra hoje), gerar_ocorrencias (de uma regra até ateData, ou de todas as regras até o horizonte da família quando recorrenciaId é omitido) configurar_horizonte (mesesAFrente 1-24 ou gerarTodas, como na tela; aumentar gera as ocorrências que faltam) excluir (regra e ocorrências futuras em aberto vão para a lixeira, restauráveis por 30 dias; as pagas ficam) e definir_codigos_pagamento (recorrência a pagar: códigos Pix/boleto por competência aaaa-mm; a ocorrência em aberto já gerada do mês recebe o código e as próximas nascem com ele; código vazio remove). Membro e administrador podem pausar, retomar, encerrar, gerar, excluir e definir códigos, como na tela; configurar_horizonte é só do administrador. O horizonte atual vem em listar_recorrencias.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":          { "type": "string", "enum": ["pausar", "retomar", "encerrar", "gerar_ocorrencias", "configurar_horizonte", "definir_codigos_pagamento", "excluir"], "description": "Ação a executar" },
            "recorrenciaId": { "type": "string", "description": "ID da regra de recorrência (obrigatório para pausar/retomar/encerrar/excluir/definir_codigos_pagamento; opcional em gerar_ocorrencias)" },
            "codigosPorCompetencia": { "type": "array", "items": { "type": "object", "properties": { "competencia": { "type": "string", "description": "Mês aaaa-mm" }, "codigo": { "type": "string", "description": "Pix copia e cola, chave Pix ou linha digitável; vazio remove" } }, "required": ["competencia"] }, "description": "definir_codigos_pagamento: códigos por competência" },
            "dataFim":       { "type": "string", "description": "Encerrar: última data da regra YYYY-MM-DD (opcional; omitido encerra hoje). Ocorrências não liquidadas depois dela são canceladas." },
            "ateData":       { "type": "string", "description": "Gerar ocorrências: gerar até esta data YYYY-MM-DD (obrigatório com recorrenciaId; sem recorrenciaId vale o horizonte da família)" },
            "mesesAFrente":  { "type": "integer", "description": "Configurar horizonte: meses à frente materializados (1-24, padrão 6)" },
            "gerarTodas":    { "type": "boolean", "description": "Configurar horizonte: true gera até a data fim de cada regra (com teto de 60 meses)" }
          },
          "required": ["acao"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var args = ArgumentosFerramenta.De(inputJson, DataReferencia.Hoje(clock));
        return args.Texto("acao") switch
        {
            "pausar" => await PausarAsync(args, cancellationToken),
            "retomar" => await RetomarAsync(args, cancellationToken),
            "encerrar" => await EncerrarAsync(args, cancellationToken),
            "gerar_ocorrencias" => await GerarOcorrenciasAsync(args, cancellationToken),
            "configurar_horizonte" => await ConfigurarHorizonteAsync(args, context, cancellationToken),
            "definir_codigos_pagamento" => await DefinirCodigosPagamentoAsync(args, cancellationToken),
            "excluir" when exclusoes is not null => await ExcluirAsync(args, exclusoes, cancellationToken),
            _ => RespostaFerramenta.AcaoInvalida("pausar", "retomar", "encerrar", "gerar_ocorrencias", "configurar_horizonte", "definir_codigos_pagamento", "excluir")
        };
    }

    private static async Task<string> ExcluirAsync(
        ArgumentosFerramenta args, ControleFinanceiro.Application.Common.Lixeira.ExclusaoLancamentoService exclusoes, CancellationToken ct)
    {
        var id = args.IdObrigatorio("recorrenciaId");
        var ocorrencias = await exclusoes.ExcluirRecorrenciaAsync(id, ct);
        return ocorrencias is null
            ? RespostaFerramenta.NaoEncontrado("recorrenciaId", "Recorrência não encontrada.")
            : RespostaFerramenta.Sucesso($"Recorrência movida para a lixeira com {ocorrencias} ocorrência(s) futura(s).", new { recorrenciaId = id });
    }

    private async Task<string> PausarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("recorrenciaId");
        await recorrencias.PausarAsync(id, ct);
        return RespostaFerramenta.Sucesso("Recorrência pausada com sucesso. Ocorrências futuras não pagas foram canceladas.", new { recorrenciaId = id });
    }

    private async Task<string> RetomarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("recorrenciaId");
        await recorrencias.RetomarAsync(id, ct);
        return RespostaFerramenta.Sucesso("Recorrência retomada com sucesso.", new { recorrenciaId = id });
    }

    private async Task<string> EncerrarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("recorrenciaId");
        if (args.Data("dataFim") is { } dataFim)
        {
            var encerrada = await recorrencias.EncerrarComDataFimAsync(id, dataFim, ct);
            return RespostaFerramenta.Sucesso(
                $"Recorrência encerrada com data fim {dataFim:dd/MM/yyyy}. Ocorrências não liquidadas depois dessa data foram canceladas.",
                new { recorrenciaId = id, dataFim = encerrada.DataFim?.ToString("yyyy-MM-dd") });
        }

        var atual = await recorrencias.ObterAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("recorrenciaId", "Regra de recorrência não encontrada.");

        // A tela exige pausar antes de encerrar; o agente faz os dois passos pelo mesmo serviço.
        if (atual.Ativa)
            await recorrencias.PausarAsync(id, ct);

        await recorrencias.EncerrarAsync(id, ct);
        return RespostaFerramenta.Sucesso("Recorrência encerrada com sucesso.", new { recorrenciaId = id });
    }

    private async Task<string> GerarOcorrenciasAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        if (args.Id("recorrenciaId") is { } id)
        {
            var ateData = args.Data("ateData")
                ?? throw Common.Validation.ValidationExceptionFactory.Create(
                    "ateData", "Informe ateData (gerar ocorrências até quando), ou omita recorrenciaId para gerar todas até o horizonte da família.");
            var geradas = await recorrencias.GerarOcorrenciasAsync(id, ateData, ct);
            return RespostaFerramenta.Sucesso(
                geradas == 0
                    ? $"Nenhuma ocorrência nova até {ateData:dd/MM/yyyy}: já estavam todas geradas."
                    : $"{geradas} ocorrência(s) gerada(s) até {ateData:dd/MM/yyyy}.",
                new { recorrenciaId = id, ocorrenciasGeradas = geradas });
        }

        var resultado = await recorrencias.GerarOcorrenciasRecorrentesNoMesAsync(DataReferencia.Hoje(clock), ct);
        return RespostaFerramenta.Sucesso(
            $"Ocorrências geradas até o horizonte da família: {resultado.OcorrenciasGeradas} nova(s) em {resultado.RegrasProcessadas} regra(s) ativa(s).",
            new
            {
                regrasEncontradas = resultado.RegrasEncontradas,
                regrasProcessadas = resultado.RegrasProcessadas,
                ocorrenciasGeradas = resultado.OcorrenciasGeradas,
                erros = resultado.Erros
            });
    }

    private async Task<string> ConfigurarHorizonteAsync(ArgumentosFerramenta args, ToolContext context, CancellationToken ct)
    {
        var atual = await configuracao.ObterAsync(context.FamiliaId, ct);
        var meses = args.Inteiro("mesesAFrente") ?? atual.MesesAFrente;
        var gerarTodas = args.Booleano("gerarTodas") ?? atual.GerarTodas;
        var nova = await configuracao.AtualizarAsync(
            context.FamiliaId,
            context.Papel == PapelFamilia.Administrador,
            new AtualizarConfiguracaoRecorrenciaRequest(meses, gerarTodas), ct);

        return RespostaFerramenta.Sucesso(
            nova.GerarTodas
                ? $"Horizonte configurado para gerar todas as ocorrências (até a data fim de cada regra, teto de {nova.MesesTetoGerarTodas} meses)."
                : $"Horizonte configurado para {nova.MesesAFrente} mês(es) à frente (até {nova.HorizonteAte:dd/MM/yyyy}).",
            new
            {
                mesesAFrente = nova.MesesAFrente,
                gerarTodas = nova.GerarTodas,
                horizonteAte = nova.HorizonteAte.ToString("yyyy-MM-dd"),
                limiteGeracaoManualAte = nova.LimiteGeracaoManualAte.ToString("yyyy-MM-dd"),
                ocorrenciasGeradas = nova.OcorrenciasGeradas
            });
    }

    private async Task<string> DefinirCodigosPagamentoAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("recorrenciaId");
        var lista = args.Lista("codigosPorCompetencia");
        if (lista is null || lista.Count == 0)
            throw Common.Validation.ValidationExceptionFactory.Create(
                "codigosPorCompetencia", "Informe codigosPorCompetencia: lista de { competencia: 'aaaa-mm', codigo }.");
        var itens = new List<CodigoPagamentoCompetenciaRequest>();
        foreach (var item in lista)
        {
            if (item is not System.Text.Json.Nodes.JsonObject objeto
                || objeto["competencia"] is not System.Text.Json.Nodes.JsonValue competencia
                || !competencia.TryGetValue<string>(out var textoCompetencia))
                throw Common.Validation.ValidationExceptionFactory.Create(
                    "codigosPorCompetencia", "Cada item deve ser { competencia: 'aaaa-mm', codigo }.");
            var codigo = objeto["codigo"] is System.Text.Json.Nodes.JsonValue valor && valor.TryGetValue<string>(out var texto) ? texto : null;
            itens.Add(new CodigoPagamentoCompetenciaRequest(textoCompetencia, codigo));
        }

        var resultado = await recorrencias.DefinirCodigosPagamentoAsync(id, new DefinirCodigosPagamentoRecorrenciaRequest(itens), ct);
        return RespostaFerramenta.Sucesso(
            $"Códigos de pagamento salvos para {itens.Count} competência(s); {resultado.OcorrenciasAtualizadas} ocorrência(s) em aberto atualizada(s).",
            new
            {
                recorrenciaId = id,
                ocorrenciasAtualizadas = resultado.OcorrenciasAtualizadas,
                competencias = resultado.Itens.Select(x => new
                {
                    competencia = x.Competencia,
                    codigo = x.Codigo,
                    tipo = x.Tipo,
                    contaId = x.ContaId,
                    vencimento = x.DataVencimento?.ToString("yyyy-MM-dd"),
                    valor = x.Valor,
                    status = x.StatusCodigo
                })
            });
    }
}
