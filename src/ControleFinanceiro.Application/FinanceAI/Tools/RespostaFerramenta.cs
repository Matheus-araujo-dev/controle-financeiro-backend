using ControleFinanceiro.Application.FinanceAI.Agente;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>Respostas padronizadas das ferramentas de cadastro que delegam aos serviços de aplicação.</summary>
internal static class RespostaFerramenta
{
    public static string Sucesso(string mensagem, object? dados = null) =>
        AgenteJson.Serializar(new { sucesso = true, mensagem, dados });

    public static string NaoEncontrado(string campo, string mensagem) =>
        ErroFerramenta.Criar(
            CodigoErroFerramenta.ReferenciaNaoEncontrada,
            mensagem,
            campo: campo,
            proximoPasso: "Confira o registro com o usuário (use carregar_contexto ou a busca correspondente) e tente de novo.");

    public static string AcaoInvalida(params string[] acoes) =>
        ErroFerramenta.Criar(
            CodigoErroFerramenta.EntradaInvalida,
            $"Ação inválida. Use: {string.Join(", ", acoes)}.",
            campo: "acao",
            opcoes: acoes.Select(a => new OpcaoSugerida(a, a)).ToList());
}
