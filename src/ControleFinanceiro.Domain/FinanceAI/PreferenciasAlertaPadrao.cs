namespace ControleFinanceiro.Domain.FinanceAI;

/// <summary>
/// Preferências usadas enquanto o usuário não salvou as suas. Derivadas da configuração antiga
/// (<see cref="ConfiguracaoNotificacao"/>: e-mail/push de vencimento e de limite de categoria), para
/// que quem já recebia alertas continue recebendo os mesmos depois da mudança. Tipos novos começam
/// ativos só na tela inicial (nenhum push/e-mail novo sem o usuário pedir).
/// </summary>
public static class PreferenciasAlertaPadrao
{
    public static IReadOnlyList<PreferenciaAlertaValor> Derivar(ConfiguracaoNotificacao? legado)
    {
        var resultado = new List<PreferenciaAlertaValor>();
        foreach (var tipo in TipoAlerta.Todos)
        {
            resultado.Add(tipo.Codigo switch
            {
                TipoAlerta.ContaPagarVencendo => DerivarVencimento(legado, tipo),
                TipoAlerta.LimiteCategoria => new PreferenciaAlertaValor(
                    tipo.Codigo,
                    Ativo: true,
                    Push: legado is { PushAtivo: true, PushLimiteCategoria: true },
                    Email: legado is { EmailAtivo: true, EmailLimiteCategoria: true },
                    Tela: true,
                    []),
                _ => new PreferenciaAlertaValor(tipo.Codigo, true, false, false, true, tipo.AntecedenciasPadrao)
            });
        }

        return resultado;
    }

    /// <summary>Completa a lista salva com os padrões dos tipos que ainda não têm preferência.</summary>
    public static IReadOnlyList<PreferenciaAlertaValor> Completar(
        IEnumerable<PreferenciaAlertaValor> salvas, ConfiguracaoNotificacao? legado)
    {
        var porTipo = salvas.ToDictionary(p => p.Tipo, StringComparer.Ordinal);
        return Derivar(legado).Select(p => porTipo.TryGetValue(p.Tipo, out var salva) ? salva : p).ToList();
    }

    private static PreferenciaAlertaValor DerivarVencimento(ConfiguracaoNotificacao? legado, DefinicaoTipoAlerta tipo)
    {
        var email = legado is { EmailAtivo: true, EmailVencimento: true };
        var push = legado is { PushAtivo: true, PushVencimento: true };
        var dias = new List<int>();
        if (email) dias.Add(legado!.EmailDiasAntecedencia);
        if (push) dias.Add(legado!.PushDiasAntecedencia);
        var antecedencias = dias.Count == 0
            ? tipo.AntecedenciasPadrao
            : dias.Select(d => Math.Clamp(d, 0, TipoAlerta.AntecedenciaMaxima)).Distinct().Order().ToList();
        return new PreferenciaAlertaValor(tipo.Codigo, true, push, email, true, antecedencias);
    }
}
