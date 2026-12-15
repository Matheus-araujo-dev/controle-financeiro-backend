using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.FinanceAI.Agente;
using ControleFinanceiro.Application.Financeiro.Investimentos;
using ControleFinanceiro.Contracts.Financeiro.Investimentos;
using ControleFinanceiro.SharedKernel.Abstractions;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Adaptador do agente para investimentos: delega ao <see cref="InvestimentoAppService"/> (ARQ-01),
/// que valida a conta vinculada e aplica as regras do agregado como na tela.
/// </summary>
public sealed class GerenciarInvestimentoTool(InvestimentoAppService investimentos, IClock clock) : IFinanceTool, IFerramentaComSimulacaoPrevia
{
    private static readonly Dictionary<string, TipoInvestimento> Tipos = new(StringComparer.OrdinalIgnoreCase)
    {
        ["renda_fixa"] = TipoInvestimento.RendaFixa,
        ["renda_variavel"] = TipoInvestimento.RendaVariavel,
        ["fundo_imobiliario"] = TipoInvestimento.FundoImobiliario,
        ["criptomoeda"] = TipoInvestimento.Criptomoeda,
        ["outro"] = TipoInvestimento.Outro
    };

    private static readonly Dictionary<string, LiquidezInvestimento> Liquidezes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["diaria"] = LiquidezInvestimento.Diaria,
        ["vencimento"] = LiquidezInvestimento.Vencimento,
        ["iliquido"] = LiquidezInvestimento.Iliquido
    };

    public string Name => "gerenciar_investimento";
    public string Description => "Gerencia investimentos: registrar novo, atualizar o cadastro (nome, emissor, tipo, liquidez, vencimento, taxa — como na tela), atualizar valor atual ou encerrar (resgatar). Na atualização do cadastro, campo omitido mantém o atual e null limpa emissor/dataVencimento/taxaAnual. Para consultar investimentos, use buscar_investimentos.";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao":              { "type": "string",  "enum": ["criar", "atualizar", "atualizar_valor", "encerrar"], "description": "Ação a executar" },
            "investimentoId":    { "type": "string",  "description": "ID do investimento (obrigatório para atualizar, atualizar_valor e encerrar)" },
            "nome":              { "type": "string",  "description": "Nome do investimento (criar/atualizar)" },
            "emissor":           { "type": "string",  "description": "Emissor do título (criar/atualizar, opcional; null limpa)" },
            "tipo":              { "type": "string",  "enum": ["renda_fixa", "renda_variavel", "fundo_imobiliario", "criptomoeda", "outro"], "description": "Tipo do investimento (criar/atualizar)" },
            "liquidez":          { "type": "string",  "enum": ["diaria", "vencimento", "iliquido"], "description": "Tipo de liquidez (criar/atualizar)" },
            "valorInvestido":    { "type": "number",  "description": "Valor aplicado em reais (criar)" },
            "dataAplicacao":     { "type": "string",  "description": "Data da aplicação YYYY-MM-DD (criar, opcional = hoje)" },
            "dataVencimento":    { "type": "string",  "description": "Data de vencimento YYYY-MM-DD (criar/atualizar, opcional; null limpa)" },
            "taxaAnual":         { "type": "number",  "description": "Taxa anual em % (criar/atualizar, opcional; null limpa)" },
            "contaBancariaId":   { "type": "string",  "description": "ID da conta bancária vinculada (criar)" },
            "valorAtual":        { "type": "number",  "description": "Novo valor atual do investimento (atualizar_valor)" },
            "valorResgate":      { "type": "number",  "description": "Valor do resgate ao encerrar (encerrar)" }
          },
          "required": ["acao"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var hoje = DataReferencia.Hoje(clock);
        var args = ArgumentosFerramenta.De(inputJson, hoje);
        return args.Texto("acao") switch
        {
            "criar" => await CriarAsync(args, hoje, cancellationToken),
            "atualizar" => await AtualizarAsync(args, cancellationToken),
            "atualizar_valor" => await AtualizarValorAsync(args, cancellationToken),
            "encerrar" => await EncerrarAsync(args, cancellationToken),
            _ => RespostaFerramenta.AcaoInvalida("criar", "atualizar", "atualizar_valor", "encerrar")
        };
    }

    private async Task<string> CriarAsync(ArgumentosFerramenta args, DateOnly hoje, CancellationToken ct)
    {
        var investimento = await investimentos.CriarAsync(new CriarInvestimentoRequest(
            args.TextoObrigatorio("nome", "Nome do investimento é obrigatório."),
            args.Texto("emissor"),
            Mapear(args, "tipo", Tipos),
            Mapear(args, "liquidez", Liquidezes),
            args.Decimal("valorInvestido") ?? 0m,
            args.Data("dataAplicacao") ?? hoje,
            args.Data("dataVencimento"),
            args.Decimal("taxaAnual"),
            args.IdObrigatorio("contaBancariaId")), ct);

        return RespostaFerramenta.Sucesso(
            $"Investimento '{investimento.Nome}' registrado: R$ {investimento.ValorInvestido:N2} aplicado em {investimento.DataAplicacao:dd/MM/yyyy}.",
            new { investimentoId = investimento.Id });
    }


    private async Task<string> AtualizarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("investimentoId");
        var atual = await investimentos.ObterPorIdAsync(id, ct);
        if (atual is null)
            return RespostaFerramenta.NaoEncontrado("investimentoId", "Investimento não encontrado.");

        // Mesmo request da tela (AtualizarInvestimentoRequest): valor investido, data de
        // aplicação e conta vinculada não mudam aqui; omitido mantém, null limpa anulável.
        var investimento = await investimentos.AtualizarAsync(id, new AtualizarInvestimentoRequest(
            args.Texto("nome") ?? atual.Nome,
            args.OuAtual("emissor", atual.Emissor, () => args.Texto("emissor")),
            args.Presente("tipo") ? Mapear(args, "tipo", Tipos) : atual.Tipo,
            args.Presente("liquidez") ? Mapear(args, "liquidez", Liquidezes) : atual.Liquidez,
            args.OuAtual("dataVencimento", atual.DataVencimento, () => args.Data("dataVencimento")),
            args.OuAtual("taxaAnual", atual.TaxaAnual, () => args.Decimal("taxaAnual"))), ct);

        return RespostaFerramenta.Sucesso($"Investimento '{investimento.Nome}' atualizado com sucesso.",
            new { investimentoId = investimento.Id });
    }

    private async Task<string> AtualizarValorAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("investimentoId");
        var valorAtual = args.Decimal("valorAtual")
            ?? throw ValidationExceptionFactory.Create("valorAtual", "valorAtual é obrigatório.");

        var investimento = await investimentos.AtualizarValorAtualAsync(id, new AtualizarValorAtualRequest(valorAtual), ct);
        return RespostaFerramenta.Sucesso(
            $"Valor atualizado para R$ {investimento.ValorAtual:N2}. Rendimento: R$ {investimento.Rendimento:N2} ({investimento.RendimentoPercent:N2}%).",
            new { investimentoId = investimento.Id });
    }

    private async Task<string> EncerrarAsync(ArgumentosFerramenta args, CancellationToken ct)
    {
        var id = args.IdObrigatorio("investimentoId");
        var valorResgate = args.Decimal("valorResgate")
            ?? throw ValidationExceptionFactory.Create("valorResgate", "valorResgate é obrigatório.");

        var investimento = await investimentos.EncerrarAsync(id, new EncerrarInvestimentoRequest(valorResgate), ct);
        return RespostaFerramenta.Sucesso(
            $"Investimento encerrado. Resgate: R$ {investimento.ValorAtual:N2}. Rendimento total: R$ {investimento.Rendimento:N2}.",
            new { investimentoId = investimento.Id });
    }

    private static T Mapear<T>(ArgumentosFerramenta args, string campo, Dictionary<string, T> opcoes)
    {
        var texto = args.Texto(campo);
        if (texto is not null && opcoes.TryGetValue(texto.Trim(), out var valor))
            return valor;

        throw ValidationExceptionFactory.Create(campo, $"{campo} inválido. Use: {string.Join(", ", opcoes.Keys)}.");
    }
}
