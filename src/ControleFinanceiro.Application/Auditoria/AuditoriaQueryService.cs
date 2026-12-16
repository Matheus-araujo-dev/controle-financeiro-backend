using System.Text.Json;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Financeiro.Common;
using ControleFinanceiro.Contracts.Auditoria;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.SharedKernel.Common;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Auditoria;

/// <summary>Filtros da consulta global de auditoria (datas locais do Brasil, inclusivas).</summary>
public sealed record ConsultaAuditoria(
    string? Tipo = null,
    DateOnly? De = null,
    DateOnly? Ate = null,
    Guid? AutorId = null,
    string? Origem = null,
    string? Acao = null,
    int Page = 1,
    int PageSize = 25);

/// <summary>
/// Histórico por entidade e consulta global da trilha de auditoria da família corrente. A trilha não
/// tem filtro global de tenant: toda consulta passa a família explicitamente.
/// </summary>
public sealed class AuditoriaQueryService(IAppDbContext db)
{
    public const int TamanhoMaximoPagina = 100;
    public const int LimiteHistorico = 500;

    /// <summary>Brasil sem horário de verão desde 2019: o dia local começa às 03:00 UTC.</summary>
    private static readonly TimeSpan FusoBrasil = TimeSpan.FromHours(-3);

    public static IReadOnlyDictionary<string, string> Acoes { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["criacao"] = "Created",
        ["edicao"] = "Updated",
        ["exclusao"] = "Deleted"
    };

    private Guid Familia => db.WorkspaceCorrente is { } id && id != Guid.Empty
        ? id
        : throw new ForbiddenException("Usuário sem família associada.");

    /// <summary>Histórico de uma entidade (mais recente primeiro). Entidade de outra família: lista vazia.</summary>
    public async Task<IReadOnlyList<AuditoriaEntradaResponse>> ObterHistoricoAsync(string tipo, Guid id, CancellationToken cancellationToken)
    {
        var definicao = CatalogoAuditoria.ObterPorSlug(tipo) ?? throw TipoInvalido(tipo);
        var (itens, _) = await db.ConsultarAuditoriaAsync(
            new FiltroAuditoria(Familia, [definicao.EntityName], EntityId: id, Take: LimiteHistorico),
            cancellationToken);
        return await MapearAsync(itens, cancellationToken);
    }

    /// <summary>
    /// Histórico de uma entidade paginado (mais recente primeiro), com o total de eventos —
    /// usado pela tela para carregar aos poucos (rolagem infinita).
    /// </summary>
    public async Task<AuditoriaListResponse> ObterHistoricoPaginadoAsync(
        string tipo, Guid id, int page, int pageSize, CancellationToken cancellationToken)
    {
        var definicao = CatalogoAuditoria.ObterPorSlug(tipo) ?? throw TipoInvalido(tipo);
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, TamanhoMaximoPagina);
        var (itens, total) = await db.ConsultarAuditoriaAsync(
            new FiltroAuditoria(Familia, [definicao.EntityName], EntityId: id, Skip: (page - 1) * pageSize, Take: pageSize),
            cancellationToken);
        var mapeados = await MapearAsync(itens, cancellationToken);
        return new AuditoriaListResponse(mapeados, page, pageSize, total, total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize));
    }

    public async Task<AuditoriaListResponse> ConsultarAsync(ConsultaAuditoria consulta, CancellationToken cancellationToken)
    {
        var familia = Familia;
        var page = Math.Max(consulta.Page, 1);
        var pageSize = Math.Clamp(consulta.PageSize, 1, TamanhoMaximoPagina);

        IReadOnlyCollection<string> entidades = string.IsNullOrWhiteSpace(consulta.Tipo)
            ? CatalogoAuditoria.Tipos.Select(t => t.EntityName).ToList()
            : [(CatalogoAuditoria.ObterPorSlug(consulta.Tipo) ?? throw TipoInvalido(consulta.Tipo)).EntityName];

        if (!string.IsNullOrWhiteSpace(consulta.Origem) && !OrigemAuditoria.EhValida(consulta.Origem))
            throw Invalido("origem", $"Origem desconhecida: {consulta.Origem}.");

        string? action = null;
        if (!string.IsNullOrWhiteSpace(consulta.Acao) && !Acoes.TryGetValue(consulta.Acao, out action))
            throw Invalido("acao", "Ação deve ser criacao, edicao ou exclusao.");

        if (consulta.De is { } de && consulta.Ate is { } ate && ate < de)
            throw Invalido("ate", "A data final deve ser igual ou posterior à inicial.");

        IReadOnlyCollection<string>? autores = null;
        if (consulta.AutorId is { } autorId)
        {
            autores = await IdentificadoresDoAutorAsync(familia, autorId, cancellationToken);
            if (autores.Count == 0)
                return new AuditoriaListResponse([], page, pageSize, 0, 0);
        }

        var origem = string.IsNullOrWhiteSpace(consulta.Origem)
            ? null
            : OrigemAuditoria.Rotulos.Keys.First(k => string.Equals(k, consulta.Origem, StringComparison.OrdinalIgnoreCase));

        var filtro = new FiltroAuditoria(
            familia,
            entidades,
            DeUtc: consulta.De is { } inicio ? InicioDoDiaUtc(inicio) : null,
            AteUtc: consulta.Ate is { } fim ? InicioDoDiaUtc(fim.AddDays(1)) : null,
            Autores: autores,
            Origem: origem,
            Action: action,
            Skip: (page - 1) * pageSize,
            Take: pageSize);

        var (itens, total) = await db.ConsultarAuditoriaAsync(filtro, cancellationToken);
        var mapeados = await MapearAsync(itens, cancellationToken);
        return new AuditoriaListResponse(mapeados, page, pageSize, total, total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize));
    }

    public async Task<AuditoriaOpcoesResponse> ObterOpcoesAsync(CancellationToken cancellationToken)
    {
        var familia = Familia;
        var membros = await db.MembrosFamilia.AsNoTracking().IgnoreQueryFilters()
            .Where(m => m.FamiliaId == familia)
            .Join(db.Usuarios.AsNoTracking(), m => m.UsuarioId, u => u.Id, (m, u) => new { u.Id, u.Nome, u.Email })
            .ToListAsync(cancellationToken);
        var chaves = await db.ApiKeys.AsNoTracking().IgnoreQueryFilters()
            .Where(k => k.FamiliaId == familia)
            .Select(k => new { k.Id, k.Nome })
            .ToListAsync(cancellationToken);

        var autores = membros
            .Select(m => new AuditoriaAutorResponse(m.Id, string.IsNullOrWhiteSpace(m.Nome) ? m.Email : m.Nome, "Membro"))
            .OrderBy(a => a.Nome, StringComparer.CurrentCultureIgnoreCase)
            .Concat(chaves
                .Select(k => new AuditoriaAutorResponse(k.Id, $"{(string.IsNullOrWhiteSpace(k.Nome) ? "Integração" : k.Nome)} (API key)", "ApiKey"))
                .OrderBy(a => a.Nome, StringComparer.CurrentCultureIgnoreCase))
            .ToList();

        return new AuditoriaOpcoesResponse(
            CatalogoAuditoria.Tipos.Select(t => new AuditoriaOpcaoResponse(t.Slug, t.Rotulo)).ToList(),
            OrigemAuditoria.Rotulos.Select(o => new AuditoriaOpcaoResponse(o.Key, o.Value)).ToList(),
            [new("criacao", "Criação"), new("edicao", "Edição"), new("exclusao", "Exclusão")],
            autores);
    }

    /// <summary>
    /// Valores de ExecutedBy de um autor: o membro grava e-mail (ou Id); as API keys do membro gravam o
    /// Id da chave. Autor de outra família não encontra nada.
    /// </summary>
    private async Task<IReadOnlyCollection<string>> IdentificadoresDoAutorAsync(Guid familia, Guid autorId, CancellationToken cancellationToken)
    {
        var resultado = new HashSet<string>(StringComparer.Ordinal);

        var membro = await db.MembrosFamilia.AsNoTracking().IgnoreQueryFilters()
            .Where(m => m.FamiliaId == familia && m.UsuarioId == autorId)
            .Join(db.Usuarios.AsNoTracking(), m => m.UsuarioId, u => u.Id, (m, u) => new { u.Id, u.Email })
            .FirstOrDefaultAsync(cancellationToken);
        if (membro is not null)
        {
            resultado.Add(membro.Id.ToString());
            if (!string.IsNullOrWhiteSpace(membro.Email))
            {
                resultado.Add(membro.Email);
                resultado.Add(membro.Email.ToLowerInvariant());
            }
        }

        var chaves = await db.ApiKeys.AsNoTracking().IgnoreQueryFilters()
            .Where(k => k.FamiliaId == familia && (k.Id == autorId || k.UsuarioId == autorId))
            .Select(k => k.Id)
            .ToListAsync(cancellationToken);
        foreach (var chave in chaves) resultado.Add(chave.ToString());

        return resultado;
    }

    private async Task<IReadOnlyList<AuditoriaEntradaResponse>> MapearAsync(IReadOnlyList<AuditEntryDto> itens, CancellationToken cancellationToken)
    {
        if (itens.Count == 0) return [];

        var autores = await HistoricoAutores.ResolverAsync(db, itens, cancellationToken);
        var referencias = await ResolverReferenciasAsync(AuditoriaFormatador.Referencias(itens).Distinct().ToList(), cancellationToken);
        var entidades = await ResolverEntidadesAsync(itens, cancellationToken);
        var nomes = new NomesAuditoria(autores, referencias, entidades);

        return itens
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.Id)
            .Select(e => AuditoriaFormatador.Mapear(e, nomes))
            .ToList();
    }

    private async Task<Dictionary<(TipoReferenciaAuditoria, Guid), string>> ResolverReferenciasAsync(
        IReadOnlyList<(TipoReferenciaAuditoria Tipo, Guid Id)> referencias,
        CancellationToken cancellationToken)
    {
        var resultado = new Dictionary<(TipoReferenciaAuditoria, Guid), string>();
        foreach (var grupo in referencias.GroupBy(r => r.Tipo))
        {
            var ids = grupo.Select(r => r.Id).Distinct().ToList();
            foreach (var (id, nome) in await NomesAsync(grupo.Key, ids, cancellationToken))
                resultado[(grupo.Key, id)] = nome;
        }

        return resultado;
    }

    /// <summary>Nome atual de cada cadastro (consultas com o filtro da família: id de outra família não resolve).</summary>
    private async Task<Dictionary<Guid, string>> NomesAsync(TipoReferenciaAuditoria tipo, List<Guid> ids, CancellationToken ct)
    {
        switch (tipo)
        {
            case TipoReferenciaAuditoria.Pessoa:
                return await db.Pessoas.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Nome, ct);
            case TipoReferenciaAuditoria.ContaGerencial:
                return await db.ContasGerenciais.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Descricao, ct);
            case TipoReferenciaAuditoria.Cartao:
                return await db.Cartoes.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Nome, ct);
            case TipoReferenciaAuditoria.ContaBancaria:
                return await db.ContasBancarias.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Nome, ct);
            case TipoReferenciaAuditoria.FormaPagamento:
                return await db.FormasPagamento.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Nome, ct);
            case TipoReferenciaAuditoria.Plano:
                return await db.Planos.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Nome, ct);
            case TipoReferenciaAuditoria.StatusConta:
                return StatusConta.Seeds().Where(s => ids.Contains(s.Id)).ToDictionary(s => s.Id, s => s.Nome);
            case TipoReferenciaAuditoria.RegraRecorrencia:
            {
                var regras = await db.RegrasRecorrencia.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Select(x => new { x.Id, x.TemplateJson }).ToListAsync(ct);
                return regras.ToDictionary(r => r.Id, r => DescricaoDoModelo(r.TemplateJson) ?? "Recorrência");
            }
            case TipoReferenciaAuditoria.FaturaCartao:
            {
                var faturas = await db.FaturasCartao.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .Join(db.Cartoes.AsNoTracking(), f => f.CartaoId, c => c.Id, (f, c) => new { f.Id, f.Competencia, c.Nome })
                    .ToListAsync(ct);
                return faturas.ToDictionary(f => f.Id, f => $"Fatura {f.Nome} {FormatarCompetencia(f.Competencia)}");
            }
            default:
                return [];
        }
    }

    private async Task<Dictionary<(string, Guid), string>> ResolverEntidadesAsync(IReadOnlyList<AuditEntryDto> itens, CancellationToken ct)
    {
        var resultado = new Dictionary<(string, Guid), string>();
        foreach (var grupo in itens.GroupBy(i => i.EntityName))
        {
            var ids = grupo.Select(i => i.EntityId).Distinct().ToList();
            Dictionary<Guid, string> nomes = grupo.Key switch
            {
                "ContaPagar" => await db.ContasPagar.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, x => x.Descricao, ct),
                "ContaReceber" => await db.ContasReceber.AsNoTracking().Where(x => ids.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, x => x.Descricao, ct),
                "Transferencia" => await DescricoesTransferenciasAsync(ids, ct),
                "Pessoa" => await NomesAsync(TipoReferenciaAuditoria.Pessoa, ids, ct),
                "ContaGerencial" => await NomesAsync(TipoReferenciaAuditoria.ContaGerencial, ids, ct),
                "RegraRecorrencia" => await NomesAsync(TipoReferenciaAuditoria.RegraRecorrencia, ids, ct),
                "FaturaCartao" => await NomesAsync(TipoReferenciaAuditoria.FaturaCartao, ids, ct),
                "Cartao" => await NomesAsync(TipoReferenciaAuditoria.Cartao, ids, ct),
                "ContaBancaria" => await NomesAsync(TipoReferenciaAuditoria.ContaBancaria, ids, ct),
                "FormaPagamento" => await NomesAsync(TipoReferenciaAuditoria.FormaPagamento, ids, ct),
                _ => []
            };
            foreach (var (id, nome) in nomes)
                resultado[(grupo.Key, id)] = string.IsNullOrWhiteSpace(nome) ? "(sem descrição)" : nome;
        }

        return resultado;
    }

    private async Task<Dictionary<Guid, string>> DescricoesTransferenciasAsync(List<Guid> ids, CancellationToken ct)
    {
        var transferencias = await db.Transferencias.AsNoTracking().Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.Descricao, x.ContaBancariaOrigemId, x.ContaBancariaDestinoId })
            .ToListAsync(ct);
        var contas = await NomesAsync(TipoReferenciaAuditoria.ContaBancaria,
            transferencias.SelectMany(t => new[] { t.ContaBancariaOrigemId, t.ContaBancariaDestinoId }).Distinct().ToList(), ct);
        return transferencias.ToDictionary(t => t.Id, t => !string.IsNullOrWhiteSpace(t.Descricao)
            ? t.Descricao!
            : $"{contas.GetValueOrDefault(t.ContaBancariaOrigemId, "?")} → {contas.GetValueOrDefault(t.ContaBancariaDestinoId, "?")}");
    }

    private static string? DescricaoDoModelo(string? templateJson)
    {
        if (string.IsNullOrWhiteSpace(templateJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(templateJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("Descricao", out var d)
                && d.ValueKind == JsonValueKind.String
                    ? d.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string FormatarCompetencia(string competencia) =>
        competencia.Length == 7 && competencia[4] == '-' ? $"{competencia[5..]}/{competencia[..4]}" : competencia;

    private static DateTime InicioDoDiaUtc(DateOnly dia) =>
        new DateTimeOffset(dia.ToDateTime(TimeOnly.MinValue), FusoBrasil).UtcDateTime;

    private static ApplicationValidationException TipoInvalido(string? tipo) =>
        Invalido("tipo", $"Tipo de entidade sem histórico: {tipo}. Use: {string.Join(", ", CatalogoAuditoria.Tipos.Select(t => t.Slug))}.");

    private static ApplicationValidationException Invalido(string campo, string mensagem) =>
        new(mensagem, new Dictionary<string, string[]> { [campo] = [mensagem] });
}
