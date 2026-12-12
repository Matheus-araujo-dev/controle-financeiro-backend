using Serilog.Core;
using Serilog.Events;

namespace ControleFinanceiro.SharedKernel.Logging;

/// <summary>
/// Mascara propriedades sensíveis dos eventos de log, inclusive dentro de objetos
/// estruturados ({@Objeto}), listas e dicionários (SEG-11).
/// </summary>
public class SensitiveDataEnricher : ILogEventEnricher
{
    public const string MaskedValue = "***REDACTED***";

    private static readonly HashSet<string> SensitivePropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Password",
        "PasswordHash",
        "ConnectionString",
        "Token",
        "Secret",
        "Key",
        "ApiKey",
        "ClientSecret",
        "AccessToken",
        "RefreshToken",
        "IdToken",
        "Authorization",
        "Credential",
        "PrivateKey",
        "PublicKey",
        "Signature",
        "Salt",
        "Senha",
        "Email",
        "EmailDestinatario",
        "EmailConvidado",
        "Telefone",
        "Remetente",
        "Cpf",
        "Cnpj",
        "CpfCnpj",
        "ChavePix",
        "ChaveProtegida",
        "KeyPrefix",
        "GoogleSubject",
        "P256dh",
        "Auth",
        "Endpoint",
        "Nonce"
    };

    public static bool EhSensivel(string nome) =>
        SensitivePropertyNames.Contains(nome)
        || nome.EndsWith("Hash", StringComparison.OrdinalIgnoreCase)
        || nome.EndsWith("Token", StringComparison.OrdinalIgnoreCase)
        || nome.EndsWith("Secret", StringComparison.OrdinalIgnoreCase)
        || nome.Contains("Password", StringComparison.OrdinalIgnoreCase)
        || nome.Contains("Senha", StringComparison.OrdinalIgnoreCase);

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        foreach (var (key, value) in logEvent.Properties.ToList())
        {
            var mascarado = EhSensivel(key) ? Mascarar(value) : Sanear(value);
            if (!ReferenceEquals(mascarado, value))
            {
                logEvent.AddOrUpdateProperty(new LogEventProperty(key, mascarado));
            }
        }
    }

    private static LogEventPropertyValue Mascarar(LogEventPropertyValue valor) =>
        valor is ScalarValue { Value: null } ? valor : new ScalarValue(MaskedValue);

    /// <summary>Percorre a estrutura e devolve a mesma instância quando nada precisou mudar.</summary>
    private static LogEventPropertyValue Sanear(LogEventPropertyValue valor)
    {
        switch (valor)
        {
            case StructureValue estrutura:
            {
                var alterou = false;
                var propriedades = new List<LogEventProperty>(estrutura.Properties.Count);
                foreach (var propriedade in estrutura.Properties)
                {
                    var novo = EhSensivel(propriedade.Name) ? Mascarar(propriedade.Value) : Sanear(propriedade.Value);
                    alterou |= !ReferenceEquals(novo, propriedade.Value);
                    propriedades.Add(ReferenceEquals(novo, propriedade.Value) ? propriedade : new LogEventProperty(propriedade.Name, novo));
                }

                return alterou ? new StructureValue(propriedades, estrutura.TypeTag) : valor;
            }
            case SequenceValue sequencia:
            {
                var itens = sequencia.Elements.Select(Sanear).ToList();
                return itens.Where((item, i) => !ReferenceEquals(item, sequencia.Elements[i])).Any()
                    ? new SequenceValue(itens)
                    : valor;
            }
            case DictionaryValue dicionario:
            {
                var alterou = false;
                var pares = new List<KeyValuePair<ScalarValue, LogEventPropertyValue>>();
                foreach (var (chave, item) in dicionario.Elements)
                {
                    var novo = chave.Value is string nome && EhSensivel(nome) ? Mascarar(item) : Sanear(item);
                    alterou |= !ReferenceEquals(novo, item);
                    pares.Add(new(chave, novo));
                }

                return alterou ? new DictionaryValue(pares) : valor;
            }
            default:
                return valor;
        }
    }
}
