using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Identidade;
using ControleFinanceiro.SharedKernel.Abstractions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.Financeiro.Recorrencias;

public sealed class AtualizarConfiguracaoRecorrenciaValidator : DomainValidator<AtualizarConfiguracaoRecorrenciaRequest>
{
    public AtualizarConfiguracaoRecorrenciaValidator()
    {
        RuleFor(x => x.MesesAFrente)
            .InclusiveBetween(Familia.HorizonteRecorrenciaMesesMinimo, Familia.HorizonteRecorrenciaMesesMaximo)
            .WithMessage(
                $"Meses à frente deve ficar entre {Familia.HorizonteRecorrenciaMesesMinimo} e {Familia.HorizonteRecorrenciaMesesMaximo}.");
    }
}

/// <summary>
/// Horizonte de recorrência da família (decisão do dono do produto): meses à frente (1 a 24,
/// padrão 6) ou "gerar todas" (até a data fim da regra, com teto de
/// <see cref="HorizonteRecorrencia.MesesTetoGerarTodas"/> meses). Qualquer membro lê; só o
/// administrador altera. Aumentar o horizonte gera as ocorrências que faltam na própria
/// requisição; diminuir não apaga nem cancela contas já geradas.
/// </summary>
public sealed class ConfiguracaoRecorrenciaAppService(
    IAppDbContext dbContext,
    ICurrentUser currentUser,
    RecorrenciaAppService recorrenciaAppService,
    IClock clock)
{
    public Task<ConfiguracaoRecorrenciaResponse> ObterAsync(CancellationToken cancellationToken) =>
        ObterAsync(ExigirFamilia(), cancellationToken);

    /// <summary>
    /// Mesma leitura para quem já resolveu a família (ferramentas do agente/MCP).
    /// Família sem cadastro (ex.: família de desenvolvimento) vale o padrão,
    /// como em <see cref="HorizonteRecorrencia.ObterConfiguracaoAsync"/>.
    /// </summary>
    public async Task<ConfiguracaoRecorrenciaResponse> ObterAsync(Guid familiaId, CancellationToken cancellationToken)
    {
        var familia = await dbContext.Familias.AsNoTracking()
            .SingleOrDefaultAsync(f => f.Id == familiaId, cancellationToken);
        return familia is null
            ? Mapear(ConfiguracaoHorizonteRecorrencia.Padrao, ocorrenciasGeradas: null)
            : Mapear(familia, ocorrenciasGeradas: null);
    }

    public Task<ConfiguracaoRecorrenciaResponse> AtualizarAsync(
        AtualizarConfiguracaoRecorrenciaRequest request, CancellationToken cancellationToken) =>
        AtualizarAsync(
            ExigirFamilia(),
            string.Equals(currentUser.Papel, PapelFamilia.Administrador.ToString(), StringComparison.OrdinalIgnoreCase),
            request, cancellationToken);

    /// <summary>
    /// Mesma alteração para quem já resolveu família e papel (ferramentas do agente/MCP,
    /// onde o papel é conferido no despacho e a família vem do contexto da ferramenta).
    /// </summary>
    public async Task<ConfiguracaoRecorrenciaResponse> AtualizarAsync(
        Guid familiaId, bool ehAdministrador,
        AtualizarConfiguracaoRecorrenciaRequest request, CancellationToken cancellationToken)
    {
        if (!ehAdministrador)
        {
            throw new ForbiddenException("Apenas administradores do workspace podem executar esta ação.");
        }

        if (request.MesesAFrente is < Familia.HorizonteRecorrenciaMesesMinimo or > Familia.HorizonteRecorrenciaMesesMaximo)
        {
            throw ValidationExceptionFactory.Create(
                "MesesAFrente",
                $"Meses à frente deve ficar entre {Familia.HorizonteRecorrenciaMesesMinimo} e {Familia.HorizonteRecorrenciaMesesMaximo}.");
        }

        var familia = await dbContext.Familias
            .SingleOrDefaultAsync(f => f.Id == familiaId, cancellationToken)
            ?? CriarFamiliaSemCadastro(familiaId);

        var anterior = new ConfiguracaoHorizonteRecorrencia(
            familia.HorizonteRecorrenciaMeses, familia.GerarTodasOcorrenciasRecorrencia);
        familia.ConfigurarHorizonteRecorrencia(request.MesesAFrente, request.GerarTodas);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Aumentou: gera agora o que falta (limitado pelo teto do horizonte). Diminuiu: nada é
        // apagado; o worker só deixa de avançar até o horizonte antigo ser alcançado.
        int? geradas = null;
        var atual = new ConfiguracaoHorizonteRecorrencia(request.MesesAFrente, request.GerarTodas);
        if (atual.MesesEfetivos > anterior.MesesEfetivos)
        {
            dbContext.DefinirWorkspaceCorrente(familiaId);
            var resultado = await recorrenciaAppService.GerarOcorrenciasRecorrentesNoMesAsync(
                DataReferencia.Hoje(clock), cancellationToken);
            geradas = resultado.OcorrenciasGeradas;
        }

        return Mapear(familia, geradas);
    }

    /// <summary>
    /// Família sem cadastro (ex.: família de desenvolvimento): cria a linha com o
    /// ID já usado como workspace para a configuração ter onde gravar.
    /// </summary>
    private Familia CriarFamiliaSemCadastro(Guid familiaId)
    {
        var familia = Familia.Criar("Família");
        dbContext.Familias.Add(familia);
        dbContext.Familias.Entry(familia).Property(f => f.Id).CurrentValue = familiaId;
        return familia;
    }

    private ConfiguracaoRecorrenciaResponse Mapear(Familia familia, int? ocorrenciasGeradas) =>
        Mapear(new ConfiguracaoHorizonteRecorrencia(
            familia.HorizonteRecorrenciaMeses, familia.GerarTodasOcorrenciasRecorrencia), ocorrenciasGeradas);

    private ConfiguracaoRecorrenciaResponse Mapear(
        ConfiguracaoHorizonteRecorrencia configuracao, int? ocorrenciasGeradas)
    {
        var hoje = DataReferencia.Hoje(clock);
        return new ConfiguracaoRecorrenciaResponse(
            configuracao.Meses,
            configuracao.GerarTodas,
            Familia.HorizonteRecorrenciaMesesPadrao,
            Familia.HorizonteRecorrenciaMesesMinimo,
            Familia.HorizonteRecorrenciaMesesMaximo,
            HorizonteRecorrencia.MesesTetoGerarTodas,
            HorizonteRecorrencia.Limite(hoje, configuracao),
            HorizonteRecorrencia.LimiteGeracaoManual(hoje, configuracao),
            ocorrenciasGeradas);
    }

    private Guid ExigirFamilia() =>
        currentUser.WorkspaceId ?? currentUser.FamiliaId
            ?? throw new AuthenticationFailedException("Usuário sem família associada.");
}
