using System.Globalization;
using System.Text.Json;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Contracts.Auditoria;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Application.Auditoria;

/// <summary>Nomes já resolvidos para montar as entradas: autores, cadastros referenciados e entidades.</summary>
public sealed record NomesAuditoria(
    IReadOnlyDictionary<string, string> Autores,
    IReadOnlyDictionary<(TipoReferenciaAuditoria Tipo, Guid Id), string> Referencias,
    IReadOnlyDictionary<(string EntityName, Guid Id), string> Entidades)
{
    public static NomesAuditoria Vazio { get; } = new(
        new Dictionary<string, string>(),
        new Dictionary<(TipoReferenciaAuditoria, Guid), string>(),
        new Dictionary<(string, Guid), string>());
}

/// <summary>
/// Transforma entradas cruas da trilha (JSON antes/depois) em texto legível: rótulos amigáveis,
/// "antes → depois" só dos campos alterados, ids trocados por nomes e valores formatados em pt-BR.
/// </summary>
public static class AuditoriaFormatador
{
    public const string Redigido = "[REDACTED]";
    public const string DadoProtegido = "(dado protegido)";
    public const string ReferenciaRemovida = "(registro removido)";

    private static readonly CultureInfo PtBr = new("pt-BR");

    public static AuditoriaEntradaResponse Mapear(AuditEntryDto entry, NomesAuditoria nomes)
    {
        var tipo = CatalogoAuditoria.ObterPorEntidade(entry.EntityName);
        var campos = tipo?.Campos ?? new Dictionary<string, CampoAuditoria>();
        using var antes = Parse(entry.BeforeJson);
        using var depois = Parse(entry.AfterJson);

        var alteracoes = ExtrairAlteracoes(entry.Action, antes?.RootElement, depois?.RootElement, campos, nomes, prefixo: null);
        var descricao = nomes.Entidades.TryGetValue((entry.EntityName, entry.EntityId), out var atual)
            ? atual
            : DescricaoDoJson(depois?.RootElement) ?? DescricaoDoJson(antes?.RootElement) ?? tipo?.Rotulo ?? entry.EntityName;

        return new AuditoriaEntradaResponse(
            entry.Id,
            tipo?.Slug ?? entry.EntityName,
            tipo?.Rotulo ?? entry.EntityName,
            entry.EntityId,
            descricao,
            !nomes.Entidades.ContainsKey((entry.EntityName, entry.EntityId)),
            InferirAcao(entry.Action, antes?.RootElement, depois?.RootElement),
            Autor(entry, nomes.Autores),
            entry.Origem,
            OrigemAuditoria.Rotulo(entry.Origem ?? (EhAutorSistema(entry, nomes.Autores) ? OrigemAuditoria.Sistema : null)),
            entry.OccurredAtUtc,
            alteracoes,
            RegraRecorrencia(depois?.RootElement ?? antes?.RootElement));
    }

    /// <summary>Recorrência que gerou o lançamento (link para a regra no histórico da conta).</summary>
    private static Guid? RegraRecorrencia(JsonElement? objeto) =>
        objeto is { ValueKind: JsonValueKind.Object } o
        && o.TryGetProperty("RegraRecorrenciaId", out var regra)
        && TentarGuid(regra, out var id)
        && id != Guid.Empty
            ? id
            : null;

    /// <summary>Ids de cadastros citados nos campos de referência das entradas (para resolver os nomes de uma vez).</summary>
    public static IEnumerable<(TipoReferenciaAuditoria Tipo, Guid Id)> Referencias(IEnumerable<AuditEntryDto> entries)
    {
        foreach (var entry in entries)
        {
            var tipo = CatalogoAuditoria.ObterPorEntidade(entry.EntityName);
            if (tipo is null) continue;
            foreach (var json in new[] { entry.BeforeJson, entry.AfterJson })
            {
                using var doc = Parse(json);
                if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var referencia in Referencias(doc.RootElement, tipo.Campos))
                    yield return referencia;
            }
        }
    }

    private static IEnumerable<(TipoReferenciaAuditoria, Guid)> Referencias(JsonElement objeto, IReadOnlyDictionary<string, CampoAuditoria> campos)
    {
        var lista = new List<(TipoReferenciaAuditoria, Guid)>();
        foreach (var prop in objeto.EnumerateObject())
        {
            if (!campos.TryGetValue(prop.Name, out var campo)) continue;
            switch (campo.Tipo)
            {
                case TipoCampoAuditoria.Referencia when campo.Referencia is { } referencia && TentarGuid(prop.Value, out var id):
                    lista.Add((referencia, id));
                    break;
                case TipoCampoAuditoria.Modelo:
                    using (var modelo = ParseTexto(prop.Value))
                    {
                        if (modelo?.RootElement.ValueKind == JsonValueKind.Object)
                            lista.AddRange(Referencias(modelo.RootElement, CatalogoAuditoria.CamposModelo));
                    }
                    break;
                case TipoCampoAuditoria.Rateios when prop.Value.ValueKind == JsonValueKind.Array:
                    foreach (var rateio in prop.Value.EnumerateArray())
                    {
                        if (rateio.ValueKind == JsonValueKind.Object
                            && rateio.TryGetProperty("ContaGerencialId", out var cg)
                            && TentarGuid(cg, out var categoriaId))
                        {
                            lista.Add((TipoReferenciaAuditoria.ContaGerencial, categoriaId));
                        }
                    }
                    break;
            }
        }

        return lista;
    }

    /// <summary>Evento gravado pela junção de pessoas (cadastro duplicado mesclado noutro).</summary>
    public const string AcaoJuncaoCadastroDuplicado = "JuncaoCadastroDuplicado";

    public static string InferirAcao(string action, JsonElement? antes, JsonElement? depois)
    {
        if (action == "Created") return "Criação";
        if (action == "Deleted") return "Exclusão";
        if (action == AcaoJuncaoCadastroDuplicado) return "Junção de cadastro duplicado";
        if (antes is null || depois is null) return "Edição";

        var antesLiq = Texto(antes.Value, "DataLiquidacao");
        var depoisLiq = Texto(depois.Value, "DataLiquidacao");
        if (string.IsNullOrEmpty(antesLiq) && !string.IsNullOrEmpty(depoisLiq)) return "Liquidação";
        if (!string.IsNullOrEmpty(antesLiq) && string.IsNullOrEmpty(depoisLiq)) return "Estorno";

        // Lixeira (exclusão lógica): ExcluidoEmUtc preenchido manda para a lixeira; limpo, restaura.
        var antesExcluido = Texto(antes.Value, "ExcluidoEmUtc");
        var depoisExcluido = Texto(depois.Value, "ExcluidoEmUtc");
        if (antes.Value.ValueKind == JsonValueKind.Object && antes.Value.TryGetProperty("ExcluidoEmUtc", out _))
        {
            if (string.IsNullOrEmpty(antesExcluido) && !string.IsNullOrEmpty(depoisExcluido)) return "Envio à lixeira";
            if (!string.IsNullOrEmpty(antesExcluido) && string.IsNullOrEmpty(depoisExcluido)) return "Restauração";
        }

        if (Texto(depois.Value, "Cancelada") == "True" && Texto(antes.Value, "Cancelada") == "False") return "Cancelamento";

        foreach (var ativo in new[] { "Ativo", "Ativa" })
        {
            var a = Texto(antes.Value, ativo);
            var d = Texto(depois.Value, ativo);
            if (a == "True" && d == "False") return "Inativação";
            if (a == "False" && d == "True") return "Reativação";
        }

        return "Edição";
    }

    private static bool EhAutorSistema(AuditEntryDto entry, IReadOnlyDictionary<string, string> autores)
    {
        var autor = entry.ExecutedBy?.Trim();
        if (string.IsNullOrWhiteSpace(autor) || autor == HistoricoMapper.AutorSistema) return true;
        return autores.TryGetValue(autor, out var nome) && nome == HistoricoMapper.AutorSistema;
    }

    /// <summary>
    /// Nome de quem fez: membro, "API key (de membro)" ou, sem pessoa, o processo pela origem
    /// (recorrência automática, importação, sistema). Nunca devolve o id cru.
    /// </summary>
    public static string Autor(AuditEntryDto entry, IReadOnlyDictionary<string, string> autores)
    {
        if (!EhAutorSistema(entry, autores))
        {
            var autor = entry.ExecutedBy.Trim();
            if (autores.TryGetValue(autor, out var nome)) return nome;
            // Sem nome resolvido: e-mail ainda identifica; um Guid cru não.
            return autor.Contains('@') ? autor : "Usuário removido";
        }

        return entry.Origem switch
        {
            OrigemAuditoria.Recorrencia => "Recorrência automática",
            OrigemAuditoria.ImportacaoFatura => "Importação de fatura",
            OrigemAuditoria.ImportacaoWhatsapp => "Importação do WhatsApp",
            null when TemRegraRecorrencia(entry) => "Recorrência automática",
            _ => "Sistema"
        };
    }

    private static bool TemRegraRecorrencia(AuditEntryDto entry)
    {
        using var doc = Parse(entry.AfterJson ?? entry.BeforeJson);
        return doc is not null
            && doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("RegraRecorrenciaId", out var regra)
            && regra.ValueKind != JsonValueKind.Null;
    }

    private static List<AlteracaoCampoResponse> ExtrairAlteracoes(
        string action,
        JsonElement? antes,
        JsonElement? depois,
        IReadOnlyDictionary<string, CampoAuditoria> campos,
        NomesAuditoria nomes,
        string? prefixo)
    {
        var resultado = new List<AlteracaoCampoResponse>();
        var fonte = depois ?? antes;
        if (fonte is not { ValueKind: JsonValueKind.Object } objeto) return resultado;

        foreach (var prop in objeto.EnumerateObject())
        {
            if (!campos.TryGetValue(prop.Name, out var campo)) continue;
            var rotulo = prefixo is null ? campo.Rotulo : $"{prefixo} · {campo.Rotulo}";
            JsonElement? valorAntes = antes is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty(prop.Name, out var va) ? va : null;
            JsonElement? valorDepois = depois is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty(prop.Name, out var vd) ? vd : null;

            if (campo.Tipo == TipoCampoAuditoria.Modelo)
            {
                using var modeloAntes = valorAntes is { } ma ? ParseTexto(ma) : null;
                using var modeloDepois = valorDepois is { } md ? ParseTexto(md) : null;
                if (modeloAntes is null && modeloDepois is null)
                {
                    AdicionarSimples(resultado, rotulo, campo, valorAntes, valorDepois, nomes, action);
                    continue;
                }

                resultado.AddRange(ExtrairAlteracoes(action, modeloAntes?.RootElement, modeloDepois?.RootElement,
                    CatalogoAuditoria.CamposModelo, nomes, campo.Rotulo));
                continue;
            }

            if (campo.Tipo == TipoCampoAuditoria.CodigosPorCompetencia)
            {
                resultado.AddRange(CodigosPorCompetencia(campo.Rotulo, valorAntes, valorDepois));
                continue;
            }

            AdicionarSimples(resultado, rotulo, campo, valorAntes, valorDepois, nomes, action);
        }

        return resultado;
    }

    private static void AdicionarSimples(
        List<AlteracaoCampoResponse> resultado,
        string rotulo,
        CampoAuditoria campo,
        JsonElement? valorAntes,
        JsonElement? valorDepois,
        NomesAuditoria nomes,
        string action)
    {
        var antes = action == "Created" ? null : Formatar(campo, valorAntes, nomes);
        var depois = action == "Deleted" ? null : Formatar(campo, valorDepois, nomes);

        if (antes is null && depois is null) return;
        if (antes == depois)
        {
            // Dado protegido (LGPD) alterado: os dois lados vêm redigidos, mas a mudança aconteceu.
            if (antes == DadoProtegido && action == "Updated")
                resultado.Add(new AlteracaoCampoResponse(rotulo, null, "alterado " + DadoProtegido));
            return;
        }

        resultado.Add(new AlteracaoCampoResponse(rotulo, antes, depois));
    }

    private static IEnumerable<AlteracaoCampoResponse> CodigosPorCompetencia(string rotulo, JsonElement? antes, JsonElement? depois)
    {
        var mapaAntes = Dicionario(antes);
        var mapaDepois = Dicionario(depois);
        foreach (var chave in mapaAntes.Keys.Union(mapaDepois.Keys).Order(StringComparer.Ordinal))
        {
            mapaAntes.TryGetValue(chave, out var a);
            mapaDepois.TryGetValue(chave, out var d);
            if (a == d) continue;
            var competencia = DateOnly.TryParseExact(chave + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var data)
                ? data.ToString("MM/yyyy", PtBr)
                : chave;
            yield return new AlteracaoCampoResponse($"{rotulo} ({competencia})", a, d);
        }
    }

    private static Dictionary<string, string> Dicionario(JsonElement? valor)
    {
        var resultado = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = valor is { } v ? ParseTexto(v) : null;
        if (doc?.RootElement.ValueKind != JsonValueKind.Object) return resultado;
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is { Length: > 0 } codigo)
                resultado[prop.Name] = codigo;
        }

        return resultado;
    }

    public static string? Formatar(CampoAuditoria campo, JsonElement? valor, NomesAuditoria nomes)
    {
        if (valor is not { } elemento || elemento.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;

        if (elemento.ValueKind == JsonValueKind.String)
        {
            var texto = elemento.GetString();
            if (string.IsNullOrEmpty(texto)) return null;
            if (texto == Redigido) return DadoProtegido;
            if (texto.StartsWith("[OMITIDO", StringComparison.Ordinal)) return texto;
        }

        switch (campo.Tipo)
        {
            case TipoCampoAuditoria.Moeda when TentarDecimal(elemento, out var dec):
                return dec.ToString("C2", PtBr);
            case TipoCampoAuditoria.Percentual when TentarDecimal(elemento, out var pct):
                return pct.ToString("0.##", PtBr) + "%";
            case TipoCampoAuditoria.Data:
                return FormatarData(elemento);
            case TipoCampoAuditoria.SimNao when elemento.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return elemento.GetBoolean() ? "Sim" : "Não";
            case TipoCampoAuditoria.Referencia when TentarGuid(elemento, out var id):
                if (id == Guid.Empty) return null;
                return campo.Referencia is { } referencia && nomes.Referencias.TryGetValue((referencia, id), out var nome)
                    ? nome
                    : ReferenciaRemovida;
            case TipoCampoAuditoria.Enumeracao when campo.Enumeracao is { } tipoEnum:
                return FormatarEnum(tipoEnum, elemento);
            case TipoCampoAuditoria.Rateios when elemento.ValueKind == JsonValueKind.Array:
                return FormatarRateios(elemento, nomes);
        }

        var bruto = elemento.ToString();
        return string.IsNullOrWhiteSpace(bruto) ? null : bruto;
    }

    private static string? FormatarRateios(JsonElement rateios, NomesAuditoria nomes)
    {
        var partes = new List<string>();
        foreach (var rateio in rateios.EnumerateArray())
        {
            if (rateio.ValueKind != JsonValueKind.Object) continue;
            var categoria = rateio.TryGetProperty("ContaGerencialId", out var cg) && TentarGuid(cg, out var id)
                && nomes.Referencias.TryGetValue((TipoReferenciaAuditoria.ContaGerencial, id), out var nome)
                    ? nome
                    : ReferenciaRemovida;
            var valor = rateio.TryGetProperty("Valor", out var v) && TentarDecimal(v, out var dec) ? dec.ToString("C2", PtBr) : "";
            partes.Add(string.IsNullOrEmpty(valor) ? categoria : $"{categoria}: {valor}");
        }

        return partes.Count == 0 ? null : string.Join("; ", partes);
    }

    private static string? FormatarData(JsonElement elemento)
    {
        var texto = elemento.ToString();
        if (string.IsNullOrWhiteSpace(texto)) return null;
        if (DateOnly.TryParseExact(texto, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var data))
            return data.ToString("dd/MM/yyyy", PtBr);
        if (DateTime.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
            return dt.ToString("dd/MM/yyyy", PtBr);
        return texto;
    }

    private static string FormatarEnum(Type tipoEnum, JsonElement elemento)
    {
        string? nome = null;
        if (elemento.ValueKind == JsonValueKind.Number && elemento.TryGetInt32(out var numero))
            nome = Enum.GetName(tipoEnum, Enum.ToObject(tipoEnum, numero));
        else if (elemento.ValueKind == JsonValueKind.String && Enum.TryParse(tipoEnum, elemento.GetString(), true, out var parsed))
            nome = parsed?.ToString();

        return nome is null ? elemento.ToString() : Humanizar(nome);
    }

    /// <summary>"PixCopiaECola" → "Pix copia e cola".</summary>
    public static string Humanizar(string nome)
    {
        var sb = new System.Text.StringBuilder(nome.Length + 8);
        for (var i = 0; i < nome.Length; i++)
        {
            var c = nome[i];
            if (i > 0 && char.IsUpper(c))
            {
                sb.Append(' ').Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static string? DescricaoDoJson(JsonElement? objeto)
    {
        if (objeto is not { ValueKind: JsonValueKind.Object } o) return null;
        foreach (var nome in new[] { "Descricao", "Nome" })
        {
            if (o.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.String
                && v.GetString() is { Length: > 0 } texto && texto != Redigido)
            {
                return texto;
            }
        }

        return null;
    }

    public static bool TentarGuid(JsonElement elemento, out Guid id)
    {
        id = Guid.Empty;
        return elemento.ValueKind == JsonValueKind.String && Guid.TryParse(elemento.GetString(), out id);
    }

    private static bool TentarDecimal(JsonElement elemento, out decimal valor)
    {
        valor = 0;
        return elemento.ValueKind == JsonValueKind.Number
            ? elemento.TryGetDecimal(out valor)
            : elemento.ValueKind == JsonValueKind.String && decimal.TryParse(elemento.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out valor);
    }

    private static string? Texto(JsonElement objeto, string propriedade) =>
        objeto.ValueKind == JsonValueKind.Object && objeto.TryGetProperty(propriedade, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.ToString()
            : null;

    private static JsonDocument? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>JSON guardado como texto dentro de outro JSON (TemplateJson, CodigosPagamentoJson).</summary>
    private static JsonDocument? ParseTexto(JsonElement elemento) =>
        elemento.ValueKind == JsonValueKind.String ? Parse(elemento.GetString()) : null;
}
