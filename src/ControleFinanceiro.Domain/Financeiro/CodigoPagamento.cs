using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ControleFinanceiro.Domain.Financeiro;

/// <summary>Tipo detectado de um código de pagamento.</summary>
public enum TipoCodigoPagamento
{
    PixCopiaECola = 1,
    ChavePix = 2,
    BoletoBancario = 3,
    BoletoArrecadacao = 4
}

/// <summary>Tipo da chave Pix quando o código é uma chave (e não um copia-e-cola).</summary>
public enum TipoChavePixCodigo
{
    Cpf = 1,
    Cnpj = 2,
    Email = 3,
    Telefone = 4,
    Aleatoria = 5
}

/// <summary>
/// Código usado para pagar uma conta: Pix copia-e-cola (BR Code EMV, com CRC16), chave Pix
/// (CPF/CNPJ/e-mail/telefone/aleatória) ou linha digitável de boleto (47 dígitos bancário,
/// 48 arrecadação; o código de barras de 44 dígitos é aceito e convertido). O valor guardado
/// é normalizado: sem espaços, pontos e traços na linha digitável.
/// </summary>
public sealed partial record CodigoPagamento
{
    public const int TamanhoMaximo = 512;

    private CodigoPagamento(TipoCodigoPagamento tipo, string valor, TipoChavePixCodigo? tipoChavePix)
    {
        Tipo = tipo;
        Valor = valor;
        TipoChavePix = tipoChavePix;
    }

    public TipoCodigoPagamento Tipo { get; }

    public string Valor { get; }

    public TipoChavePixCodigo? TipoChavePix { get; }

    /// <summary>Analisa e normaliza o código; lança <see cref="ArgumentException"/> com a mensagem para o usuário.</summary>
    public static CodigoPagamento Analisar(string? entrada)
    {
        if (string.IsNullOrWhiteSpace(entrada))
            throw new ArgumentException("Informe o código de pagamento.", nameof(entrada));

        var texto = entrada.Trim();
        if (texto.Length > TamanhoMaximo)
            throw new ArgumentException($"O código de pagamento excede {TamanhoMaximo} caracteres.", nameof(entrada));

        if (texto.StartsWith("000201", StringComparison.Ordinal))
            return AnalisarPixCopiaECola(texto);

        if (SomenteDigitosESeparadores().IsMatch(texto))
        {
            var digitos = new string(texto.Where(char.IsAsciiDigit).ToArray());
            switch (digitos.Length)
            {
                case 47:
                    return new CodigoPagamento(TipoCodigoPagamento.BoletoBancario, ValidarLinhaBancaria(digitos), null);
                case 48:
                    return new CodigoPagamento(TipoCodigoPagamento.BoletoArrecadacao, ValidarLinhaArrecadacao(digitos), null);
                case 44:
                    return digitos[0] == '8'
                        ? new CodigoPagamento(TipoCodigoPagamento.BoletoArrecadacao, LinhaArrecadacaoDoCodigoDeBarras(digitos), null)
                        : new CodigoPagamento(TipoCodigoPagamento.BoletoBancario, LinhaBancariaDoCodigoDeBarras(digitos), null);
            }

            var chave = TentarChaveNumerica(texto, digitos);
            if (chave is not null) return chave;
            throw new ArgumentException(
                "Código de pagamento não reconhecido: a linha digitável tem 47 (boleto) ou 48 dígitos (concessionária/tributo), o código de barras 44, e CPF/CNPJ precisam ser válidos.",
                nameof(entrada));
        }

        if (texto.Contains('@', StringComparison.Ordinal))
        {
            var email = texto.ToLowerInvariant();
            if (email.Length > 77 || !EmailValido().IsMatch(email))
                throw new ArgumentException("E-mail da chave Pix inválido.", nameof(entrada));
            return new CodigoPagamento(TipoCodigoPagamento.ChavePix, email, TipoChavePixCodigo.Email);
        }

        if (Guid.TryParseExact(texto, "D", out var evp))
            return new CodigoPagamento(TipoCodigoPagamento.ChavePix, evp.ToString("D"), TipoChavePixCodigo.Aleatoria);

        throw new ArgumentException(
            "Código de pagamento não reconhecido. Use um Pix copia-e-cola, uma chave Pix (CPF, CNPJ, e-mail, telefone ou aleatória) ou a linha digitável do boleto.",
            nameof(entrada));
    }

    public static bool TentarAnalisar(string? entrada, out CodigoPagamento? codigo, out string? erro)
    {
        try
        {
            codigo = Analisar(entrada);
            erro = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            codigo = null;
            erro = ex.Message.Split(" (Parameter", 2)[0];
            return false;
        }
    }

    /// <summary>Valor do boleto (linha digitável) ou do Pix (tag 54); nulo quando o código não traz valor.</summary>
    public decimal? ObterValor()
    {
        switch (Tipo)
        {
            case TipoCodigoPagamento.BoletoBancario:
            {
                var valor = decimal.Parse(Valor.AsSpan(37, 10), CultureInfo.InvariantCulture) / 100m;
                return valor > 0 ? valor : null;
            }
            case TipoCodigoPagamento.BoletoArrecadacao:
            {
                // Identificador de valor: 6 ou 8 = valor efetivo em reais; 7 ou 9 = referência.
                if (Valor[2] != '6' && Valor[2] != '8') return null;
                var barras = CodigoDeBarrasArrecadacao(Valor);
                var valor = decimal.Parse(barras.AsSpan(4, 11), CultureInfo.InvariantCulture) / 100m;
                return valor > 0 ? valor : null;
            }
            case TipoCodigoPagamento.PixCopiaECola:
            {
                var campos = LerTlv(Valor);
                return campos.TryGetValue("54", out var texto)
                       && decimal.TryParse(texto, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var valor)
                       && valor > 0
                    ? valor
                    : null;
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// Vencimento do boleto bancário pelo fator de vencimento. O fator reiniciou em 22/02/2025
    /// (fator 1000); entre as duas leituras, fica a mais próxima de <paramref name="referencia"/>.
    /// </summary>
    public DateOnly? ObterVencimento(DateOnly referencia)
    {
        if (Tipo != TipoCodigoPagamento.BoletoBancario) return null;
        var fator = int.Parse(Valor.AsSpan(33, 4), CultureInfo.InvariantCulture);
        if (fator == 0) return null;
        var antigo = new DateOnly(1997, 10, 7).AddDays(fator);
        var novo = new DateOnly(2025, 2, 22).AddDays(fator - 1000);
        var distanciaAntigo = Math.Abs(antigo.DayNumber - referencia.DayNumber);
        var distanciaNovo = Math.Abs(novo.DayNumber - referencia.DayNumber);
        return distanciaNovo <= distanciaAntigo ? novo : antigo;
    }

    /// <summary>Nome do recebedor no Pix copia-e-cola (tag 59).</summary>
    public string? ObterNomeRecebedor() =>
        Tipo == TipoCodigoPagamento.PixCopiaECola && LerTlv(Valor).TryGetValue("59", out var nome)
            ? nome.Trim()
            : null;

    public static string DescreverTipo(TipoCodigoPagamento tipo) => tipo switch
    {
        TipoCodigoPagamento.PixCopiaECola => "Pix copia e cola",
        TipoCodigoPagamento.ChavePix => "Chave Pix",
        TipoCodigoPagamento.BoletoBancario => "Boleto",
        TipoCodigoPagamento.BoletoArrecadacao => "Boleto de concessionária/tributo",
        _ => tipo.ToString()
    };

    /// <summary>Procura códigos (linhas digitáveis, códigos de barras e Pix copia-e-cola) em um texto livre.</summary>
    public static IReadOnlyList<CodigoPagamento> ProcurarEmTexto(string? texto)
    {
        var achados = new List<CodigoPagamento>();
        if (string.IsNullOrWhiteSpace(texto)) return achados;

        foreach (Match match in PixNoTexto().Matches(texto))
        {
            // O BR Code termina no CRC (6304 + 4 hex); o texto extraído pode quebrar linha no meio.
            var bruto = match.Value.Replace("\r", string.Empty, StringComparison.Ordinal)
                .Replace("\n", string.Empty, StringComparison.Ordinal);
            if (TentarAnalisar(bruto, out var pix, out _)) achados.Add(pix!);
        }

        foreach (Match match in SequenciaNumerica().Matches(texto))
        {
            var digitos = new string(match.Value.Where(char.IsAsciiDigit).ToArray());
            var achou = false;
            foreach (var tamanho in new[] { 48, 47, 44 })
            {
                for (var inicio = 0; !achou && inicio + tamanho <= digitos.Length; inicio++)
                {
                    var trecho = digitos.Substring(inicio, tamanho);
                    if (TentarAnalisar(trecho, out var boleto, out _) && boleto!.Tipo != TipoCodigoPagamento.ChavePix)
                    {
                        achados.Add(boleto);
                        achou = true;
                    }
                }
                if (achou) break;
            }
        }

        return achados.DistinctBy(x => x.Valor).ToArray();
    }

    private static CodigoPagamento AnalisarPixCopiaECola(string texto)
    {
        var valor = texto.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
        if (valor.Length < 30 || valor[^8..^4] != "6304")
            throw new ArgumentException("Pix copia e cola incompleto: falta o CRC no final do código.", nameof(texto));
        var esperado = Crc16(valor[..^4]);
        if (!string.Equals(esperado, valor[^4..], StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Pix copia e cola inválido: o CRC não confere (o código pode ter sido copiado pela metade).", nameof(texto));
        if (LerTlv(valor).Count == 0)
            throw new ArgumentException("Pix copia e cola inválido: estrutura do código não reconhecida.", nameof(texto));
        return new CodigoPagamento(TipoCodigoPagamento.PixCopiaECola, valor[..^4] + valor[^4..].ToUpperInvariant(), null);
    }

    private static CodigoPagamento? TentarChaveNumerica(string texto, string digitos)
    {
        if (texto.StartsWith('+'))
        {
            return digitos.Length is >= 12 and <= 13
                ? new CodigoPagamento(TipoCodigoPagamento.ChavePix, "+" + digitos, TipoChavePixCodigo.Telefone)
                : null;
        }

        if (digitos.Length == 11 && CpfValido(digitos))
            return new CodigoPagamento(TipoCodigoPagamento.ChavePix, digitos, TipoChavePixCodigo.Cpf);
        if (digitos.Length == 14 && CnpjValido(digitos))
            return new CodigoPagamento(TipoCodigoPagamento.ChavePix, digitos, TipoChavePixCodigo.Cnpj);
        if (digitos.Length == 11 && digitos[2] == '9')
            return new CodigoPagamento(TipoCodigoPagamento.ChavePix, "+55" + digitos, TipoChavePixCodigo.Telefone);
        if (digitos.Length == 13 && digitos.StartsWith("55", StringComparison.Ordinal))
            return new CodigoPagamento(TipoCodigoPagamento.ChavePix, "+" + digitos, TipoChavePixCodigo.Telefone);
        return null;
    }

    private static string ValidarLinhaBancaria(string linha)
    {
        if (Modulo10(linha[..9]) != linha[9] - '0'
            || Modulo10(linha[10..20]) != linha[20] - '0'
            || Modulo10(linha[21..31]) != linha[31] - '0')
            throw new ArgumentException("Linha digitável inválida: o dígito verificador de um dos campos não confere.", nameof(linha));
        var barras = linha[..4] + linha[32] + linha[33..47] + linha[4..9] + linha[10..20] + linha[21..31];
        if (DvGeralBancario(barras) != barras[4] - '0')
            throw new ArgumentException("Linha digitável inválida: o dígito verificador geral não confere.", nameof(linha));
        return linha;
    }

    private static string LinhaBancariaDoCodigoDeBarras(string barras)
    {
        if (DvGeralBancario(barras) != barras[4] - '0')
            throw new ArgumentException("Código de barras inválido: o dígito verificador não confere.", nameof(barras));
        var campo1 = barras[..4] + barras[19..24];
        var campo2 = barras[24..34];
        var campo3 = barras[34..44];
        return campo1 + Modulo10(campo1) + campo2 + Modulo10(campo2) + campo3 + Modulo10(campo3) + barras[4] + barras[5..19];
    }

    private static string ValidarLinhaArrecadacao(string linha)
    {
        if (linha[0] != '8')
            throw new ArgumentException("Linha digitável de 48 dígitos inválida: deveria começar com 8.", nameof(linha));
        var modulo11 = UsaModulo11(linha[2]);
        for (var bloco = 0; bloco < 4; bloco++)
        {
            var dados = linha.Substring(bloco * 12, 11);
            var dv = modulo11 ? Modulo11Arrecadacao(dados) : Modulo10(dados);
            if (dv != linha[(bloco * 12) + 11] - '0')
                throw new ArgumentException($"Linha digitável inválida: o dígito verificador do bloco {bloco + 1} não confere.", nameof(linha));
        }
        ValidarDvGeralArrecadacao(CodigoDeBarrasArrecadacao(linha));
        return linha;
    }

    private static string LinhaArrecadacaoDoCodigoDeBarras(string barras)
    {
        ValidarDvGeralArrecadacao(barras);
        var modulo11 = UsaModulo11(barras[2]);
        var sb = new StringBuilder(48);
        for (var bloco = 0; bloco < 4; bloco++)
        {
            var dados = barras.Substring(bloco * 11, 11);
            sb.Append(dados).Append(modulo11 ? Modulo11Arrecadacao(dados) : Modulo10(dados));
        }
        return sb.ToString();
    }

    private static void ValidarDvGeralArrecadacao(string barras)
    {
        if (!"6789".Contains(barras[2], StringComparison.Ordinal))
            throw new ArgumentException("Código de arrecadação inválido: identificador de valor desconhecido.", nameof(barras));
        var semDv = barras[..3] + barras[4..];
        var dv = UsaModulo11(barras[2]) ? Modulo11Arrecadacao(semDv) : Modulo10(semDv);
        if (dv != barras[3] - '0')
            throw new ArgumentException("Código de arrecadação inválido: o dígito verificador geral não confere.", nameof(barras));
    }

    private static string CodigoDeBarrasArrecadacao(string linha) =>
        linha[..11] + linha[12..23] + linha[24..35] + linha[36..47];

    private static bool UsaModulo11(char identificador) => identificador is '8' or '9';

    public static int Modulo10(string numero)
    {
        var soma = 0;
        var peso = 2;
        for (var i = numero.Length - 1; i >= 0; i--)
        {
            var produto = (numero[i] - '0') * peso;
            soma += (produto / 10) + (produto % 10);
            peso = peso == 2 ? 1 : 2;
        }
        return (10 - (soma % 10)) % 10;
    }

    private static int SomaModulo11(string numero)
    {
        var soma = 0;
        var peso = 2;
        for (var i = numero.Length - 1; i >= 0; i--)
        {
            soma += (numero[i] - '0') * peso;
            peso = peso == 9 ? 2 : peso + 1;
        }
        return soma;
    }

    public static int Modulo11Arrecadacao(string numero)
    {
        var resto = SomaModulo11(numero) % 11;
        return resto is 0 or 1 ? 0 : 11 - resto;
    }

    public static int DvGeralBancario(string barras)
    {
        var dv = 11 - (SomaModulo11(barras[..4] + barras[5..]) % 11);
        return dv is 0 or 10 or 11 ? 1 : dv;
    }

    public static string Crc16(string payload)
    {
        ushort crc = 0xFFFF;
        foreach (var b in Encoding.UTF8.GetBytes(payload))
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc.ToString("X4", CultureInfo.InvariantCulture);
    }

    private static Dictionary<string, string> LerTlv(string payload)
    {
        var campos = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = 0;
        while (i + 4 <= payload.Length)
        {
            var id = payload.Substring(i, 2);
            if (!int.TryParse(payload.AsSpan(i + 2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var tamanho)
                || i + 4 + tamanho > payload.Length)
                return [];
            campos[id] = payload.Substring(i + 4, tamanho);
            i += 4 + tamanho;
        }
        return i == payload.Length ? campos : [];
    }

    private static bool CpfValido(string cpf)
    {
        if (cpf.Distinct().Count() == 1) return false;
        int Dv(int quantidade)
        {
            var soma = 0;
            for (var i = 0; i < quantidade; i++) soma += (cpf[i] - '0') * (quantidade + 1 - i);
            var resto = soma % 11;
            return resto < 2 ? 0 : 11 - resto;
        }
        return Dv(9) == cpf[9] - '0' && Dv(10) == cpf[10] - '0';
    }

    private static bool CnpjValido(string cnpj)
    {
        if (cnpj.Distinct().Count() == 1) return false;
        int Dv(int quantidade)
        {
            int[] pesos = quantidade == 12
                ? [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]
                : [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
            var soma = 0;
            for (var i = 0; i < quantidade; i++) soma += (cnpj[i] - '0') * pesos[i];
            var resto = soma % 11;
            return resto < 2 ? 0 : 11 - resto;
        }
        return Dv(12) == cnpj[12] - '0' && Dv(13) == cnpj[13] - '0';
    }

    [GeneratedRegex(@"^\+?[\d\s.\-/()]+$")]
    private static partial Regex SomenteDigitosESeparadores();

    [GeneratedRegex(@"^[a-z0-9._%+\-]+@[a-z0-9.\-]+\.[a-z]{2,}$")]
    private static partial Regex EmailValido();

    [GeneratedRegex(@"000201[\s\S]{20,600}?6304[0-9A-Fa-f]{4}")]
    private static partial Regex PixNoTexto();

    [GeneratedRegex(@"\d[\d\s.\-]{42,70}\d")]
    private static partial Regex SequenciaNumerica();
}
