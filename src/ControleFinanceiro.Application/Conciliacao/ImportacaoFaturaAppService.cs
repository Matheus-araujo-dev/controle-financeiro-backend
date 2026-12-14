using System.Security.Cryptography;
using System.Text.Json;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Application.Financeiro.Importacao;
using ControleFinanceiro.Contracts.Conciliacao;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Conciliacao;

/// <summary>
/// Entrada única da importação de fatura (R2-IMP-04/05/14). O envio só valida e guarda o arquivo e
/// responde na hora; leitura, OCR, detecção de cartão/fatura e sugestões rodam em segundo plano
/// (<see cref="ImportacaoFaturaExecutor"/>), com o estado gravado em <see cref="ImportacaoFatura"/>.
/// </summary>
public sealed class ImportacaoFaturaAppService(
    IAppDbContext db,
    IArquivoImportacaoFaturaStorage arquivos,
    IPdfFaturaReader leitorPdf,
    AberturaRevisaoFaturaAppService abertura,
    SenhasImportacaoFatura senhas,
    ImportacaoFaturaExecutor executor,
    IClock clock,
    ILogger<ImportacaoFaturaAppService> logger)
{
    private static readonly JsonSerializerOptions JsonWeb = new(JsonSerializerDefaults.Web);

    /// <summary>Estados "aguardando" sem resposta do usuário expiram, e o arquivo guardado é apagado.</summary>
    internal static readonly TimeSpan ValidadeAguardando = TimeSpan.FromHours(24);

    public static FormatoArquivo? IdentificarFormato(string? nomeArquivo) => Path.GetExtension(nomeArquivo ?? string.Empty).ToLowerInvariant() switch
    {
        ".pdf" => FormatoArquivo.Pdf,
        ".csv" or ".txt" => FormatoArquivo.Csv,
        ".ofx" => FormatoArquivo.Ofx,
        _ => null
    };

    public static long LimiteBytes(FormatoArquivo formato) => formato == FormatoArquivo.Pdf ? PdfFaturaUpload.MaxBytes : PdfFaturaUpload.MaxBytesTexto;

    /// <summary>Valida e guarda o arquivo e põe a importação na fila. Nulo: cartão ou fatura informados não existem.</summary>
    public async Task<ImportacaoFaturaResponse?> EnviarAsync(string nomeArquivo, string? contentType, Stream arquivo, string? senha,
        Guid? cartaoId, Guid? faturaId, CancellationToken ct)
    {
        var familiaId = db.WorkspaceCorrente ?? throw new UnauthorizedAccessException("Workspace obrigatório para importar faturas.");
        var formato = IdentificarFormato(nomeArquivo) ?? throw Erro("arquivo", "Envie a fatura em PDF, CSV ou OFX.");
        if (senha?.Length > 128) throw Erro("senha", "A senha do PDF deve ter até 128 caracteres.");
        if (cartaoId.HasValue && !await db.Cartoes.AnyAsync(x => x.Id == cartaoId.Value, ct)) return null;
        if (faturaId.HasValue)
        {
            var cartaoDaFatura = await db.FaturasCartao.Where(x => x.Id == faturaId.Value).Select(x => (Guid?)x.CartaoId).SingleOrDefaultAsync(ct);
            if (!cartaoDaFatura.HasValue) return null;
            if (cartaoId.HasValue && cartaoId != cartaoDaFatura) throw Erro("cartaoId", "A fatura selecionada é de outro cartão.");
        }

        var limite = LimiteBytes(formato);
        await using var buffer = await PdfFaturaUpload.BufferizarAsync(arquivo, limite,
            Erro("arquivo", formato == FormatoArquivo.Pdf ? PdfFaturaUpload.MensagemLimite : PdfFaturaUpload.MensagemLimiteTexto), ct);
        if (buffer.Length == 0) throw Erro("arquivo", "Arquivo vazio.");
        if (formato == FormatoArquivo.Pdf && !await PdfFaturaUpload.TemAssinaturaPdfAsync(buffer, ct))
            throw Erro("arquivo", "O arquivo enviado não é um PDF.");

        var conteudo = new byte[buffer.Length];
        buffer.Position = 0;
        await buffer.ReadExactlyAsync(conteudo, ct);
        var hash = Convert.ToHexString(SHA256.HashData(conteudo));

        // Duplo clique ou reenvio enquanto o primeiro ainda está na fila: devolve o mesmo envio.
        var emAndamento = await db.ImportacoesFatura.AsNoTracking()
            .Where(x => x.HashArquivo == hash && x.Status == StatusImportacaoFatura.Processando
                && x.CartaoIdInformado == cartaoId && x.FaturaIdInformada == faturaId)
            .OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
        if (emAndamento is not null) return await MontarAsync(emAndamento, ct);

        var importacao = ImportacaoFatura.Criar(Path.GetFileName(nomeArquivo), formato, hash, conteudo.Length, cartaoId, faturaId);
        var chave = await arquivos.SalvarAsync(familiaId, importacao.Id, importacao.NomeArquivo,
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType, conteudo, ct);
        importacao.DefinirArquivo(chave);
        db.ImportacoesFatura.Add(importacao);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await arquivos.RemoverAsync(chave, CancellationToken.None);
            throw;
        }

        // A senha não é gravada: fica só em memória até o processamento. Se o servidor reiniciar antes,
        // a importação volta como "aguardandoSenha" e a tela pede a senha de novo.
        if (!string.IsNullOrEmpty(senha)) senhas.Guardar(importacao.Id, senha);
        executor.Sinalizar();
        return await MontarAsync(importacao, ct);
    }

    public async Task<ImportacaoFaturaResponse?> ObterAsync(Guid id, CancellationToken ct)
    {
        var importacao = await db.ImportacoesFatura.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return importacao is null ? null : await MontarAsync(importacao, ct);
    }

    /// <summary>Continua um envio parado em "aguardandoCartao" (cartão escolhido) ou "aguardandoSenha" (senha).</summary>
    public async Task<ImportacaoFaturaResponse?> RetomarAsync(Guid id, RetomarImportacaoFaturaRequest request, CancellationToken ct)
    {
        var importacao = await db.ImportacoesFatura.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (importacao is null) return null;
        if (request.Senha?.Length > 128) throw Erro("senha", "A senha do PDF deve ter até 128 caracteres.");
        if (importacao.Status == StatusImportacaoFatura.AguardandoCartao && !request.CartaoId.HasValue)
            throw Erro("cartaoId", "Escolha o cartão desta fatura.");
        if (importacao.Status == StatusImportacaoFatura.AguardandoSenha && string.IsNullOrEmpty(request.Senha))
            throw Erro("senha", "Informe a senha do PDF.");
        if (request.CartaoId.HasValue && !await db.Cartoes.AnyAsync(x => x.Id == request.CartaoId.Value, ct))
            throw Erro("cartaoId", "Cartão não encontrado.");

        importacao.Retomar(request.CartaoId);
        await db.SaveChangesAsync(ct);
        if (!string.IsNullOrEmpty(request.Senha)) senhas.Guardar(importacao.Id, request.Senha);
        executor.Sinalizar();
        return await MontarAsync(importacao, ct);
    }

    /// <summary>Lê os lançamentos de um arquivo de fatura já em disco/memória (stream posicionável).</summary>
    public async Task<CsvFaturaParser.ParseResult> LerArquivoAsync(Stream arquivo, FormatoArquivo formato, DateOnly? vencimentoDaFatura,
        string? senha, CancellationToken ct)
    {
        if (formato == FormatoArquivo.Pdf) return await leitorPdf.ParseAsync(arquivo, ct, vencimentoDaFatura, senha);

        using var memoria = new MemoryStream();
        await arquivo.CopyToAsync(memoria, ct);
        var bytes = memoria.ToArray();
        return formato == FormatoArquivo.Ofx
            ? OfxFaturaParser.Parse(OfxTransacoesReader.Decodificar(bytes))
            : CsvFaturaParser.Parse(OfxTransacoesReader.Decodificar(bytes));
    }

    /// <summary>
    /// Cancela um envio que ainda não terminou. O trabalhador confere o cancelamento antes de abrir a
    /// revisão e nunca grava um resultado por cima dele; se a revisão já tinha sido aberta quando o
    /// cancelamento chegou, a importação já está concluída e a resposta é 422.
    /// </summary>
    public async Task<ImportacaoFaturaResponse?> CancelarAsync(Guid id, CancellationToken ct)
    {
        for (var tentativa = 0; ; tentativa++)
        {
            db.LimparChangeTracker();
            var importacao = await db.ImportacoesFatura.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (importacao is null) return null;

            importacao.Cancelar();
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException) when (tentativa < 3)
            {
                // O trabalhador gravou uma etapa no mesmo instante: lê de novo e decide outra vez.
                continue;
            }

            senhas.Esquecer(id);
            if (importacao.ArquivoParaRemover is { } chave)
            {
                try
                {
                    await arquivos.RemoverAsync(chave, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Não foi possível apagar o arquivo da importação de fatura {ImportacaoId}.", id);
                }
            }

            return await MontarAsync(importacao, ct);
        }
    }

    /// <summary>
    /// Apaga, em todas as famílias, os registros de envio já terminados (concluídos ou com falha)
    /// há mais de <paramref name="limiteUtc"/>. A fatura e a revisão abertas pelo envio não são
    /// tocadas — o registro é só o acompanhamento do processamento. Sem filtro de família de
    /// propósito: é limpeza por idade, sem leitura de conteúdo.
    /// </summary>
    public Task<int> RemoverTerminadasAntesDeAsync(DateTime limiteUtc, CancellationToken ct) =>
        db.ImportacoesFatura.IgnoreQueryFilters()
            .Where(x => (x.Status == StatusImportacaoFatura.Concluida || x.Status == StatusImportacaoFatura.Falhou)
                && x.ChaveArquivo == null
                && x.UpdatedAtUtc < limiteUtc)
            .ExecuteDeleteAsync(ct);

    private Task<bool> FoiCanceladaAsync(Guid id, CancellationToken ct) =>
        db.ImportacoesFatura.AsNoTracking()
            .AnyAsync(x => x.Id == id && x.Status == StatusImportacaoFatura.Falhou && x.ErroCodigo == ImportacaoFatura.CodigoCancelada, ct);

    /// <summary>
    /// Corpo do trabalho em segundo plano, já no workspace da importação. Assume o envio (uma instância
    /// por vez, pelo token de concorrência), processa e grava o estado final. Falha inesperada devolve o
    /// envio à fila até <see cref="ImportacaoFatura.MaximoTentativas"/>.
    /// </summary>
    public async Task ProcessarAsync(Guid id, TimeSpan validadeDoProcessamento, CancellationToken ct)
    {
        var importacao = await db.ImportacoesFatura.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (importacao is null || !importacao.PodeSerAssumida(clock.UtcNow, validadeDoProcessamento)) return;

        if (importacao.Tentativas >= ImportacaoFatura.MaximoTentativas)
        {
            await EncerrarAsync(id, x => x.Falhar(CodigoErroImportacaoFatura.ErroInterno, "Não foi possível processar o arquivo. Envie-o de novo."), ct);
            return;
        }

        importacao.IniciarProcessamento(clock.UtcNow);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Outra instância assumiu este envio.
            db.LimparChangeTracker();
            return;
        }

        try
        {
            await ExecutarAsync(importacao, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Servidor parando: o envio fica em "processando" e é retomado na próxima subida.
            throw;
        }
        catch (PdfProtegidoPorSenhaException ex)
        {
            await EncerrarAsync(id, x => x.AguardarSenha(ex.Codigo, ex.Message), ct);
        }
        catch (ApplicationValidationException ex)
        {
            var mensagem = ex.Errors.SelectMany(e => e.Value).FirstOrDefault() ?? ex.Message;
            await EncerrarAsync(id, x => x.Falhar(CodigoErroImportacaoFatura.ArquivoInvalido, mensagem), ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException
            && ex.TargetSite?.DeclaringType?.Assembly.GetName().Name is "ControleFinanceiro.Domain" or "ControleFinanceiro.Application")
        {
            logger.LogWarning(ex, "Importação de fatura {ImportacaoId} recusada por regra de negócio.", id);
            await EncerrarAsync(id, x => x.Falhar(CodigoErroImportacaoFatura.RegraDeNegocio, ex.Message), ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Falha ao processar a importação de fatura {ImportacaoId}.", id);
            await EncerrarAsync(id, x =>
            {
                if (x.Tentativas >= ImportacaoFatura.MaximoTentativas)
                    x.Falhar(CodigoErroImportacaoFatura.ErroInterno, "Não foi possível processar o arquivo. Envie-o de novo.");
                else
                    x.LiberarParaNovaTentativa();
            }, ct);
        }
    }

    /// <summary>Encerra envios "aguardando" que o usuário abandonou, liberando o arquivo guardado.</summary>
    public async Task<int> ExpirarAguardandoAsync(CancellationToken ct)
    {
        var limite = clock.UtcNow - ValidadeAguardando;
        var ids = await db.ImportacoesFatura.AsNoTracking()
            .Where(x => (x.Status == StatusImportacaoFatura.AguardandoCartao || x.Status == StatusImportacaoFatura.AguardandoSenha) && x.UpdatedAtUtc < limite)
            .Select(x => x.Id).ToListAsync(ct);
        foreach (var id in ids)
            await EncerrarAsync(id, x => x.Falhar(CodigoErroImportacaoFatura.Expirada, "A importação ficou aguardando resposta por muito tempo. Envie o arquivo de novo."), ct);
        return ids.Count;
    }

    private async Task ExecutarAsync(ImportacaoFatura importacao, CancellationToken ct)
    {
        var id = importacao.Id;
        var chave = importacao.ChaveArquivo ?? throw Erro("arquivo", "O arquivo desta importação não está mais disponível. Envie-o de novo.");
        var faturaInformada = importacao.FaturaIdInformada.HasValue
            ? await db.FaturasCartao.AsNoTracking().Where(x => x.Id == importacao.FaturaIdInformada.Value)
                .Select(x => new { x.Id, x.DataVencimento }).SingleOrDefaultAsync(ct)
            : null;

        if (await ReaproveitarPorHashAsync(importacao, ct)) return;

        CsvFaturaParser.ParseResult leitura;
        await using (var origem = await arquivos.AbrirLeituraAsync(chave, ct))
        await using (var buffer = await PdfFaturaUpload.BufferizarAsync(origem, LimiteBytes(importacao.Formato),
            Erro("arquivo", "O arquivo excede o limite permitido."), ct))
        {
            var senha = senhas.Ler(id);
            leitura = await LerArquivoAsync(buffer, importacao.Formato, faturaInformada?.DataVencimento, senha, ct);
            if (leitura.ProtegidoPorSenha) throw new PdfProtegidoPorSenhaException(!string.IsNullOrEmpty(senha));
        }

        // Cancelada durante a leitura (a parte demorada): não abre fatura nem revisão.
        if (await FoiCanceladaAsync(id, ct)) return;

        await AtualizarAsync(id, x => x.DefinirEtapa(ImportacaoFatura.Etapas.Deteccao), ct);
        var resultado = await abertura.AbrirAsync(
            new PedidoAberturaRevisao(importacao.NomeArquivo, importacao.HashArquivo, importacao.Formato, leitura,
                importacao.CartaoIdInformado, importacao.FaturaIdInformada),
            ct,
            antesDasSugestoes: token => AtualizarAsync(id, x => x.DefinirEtapa(ImportacaoFatura.Etapas.Sugestoes), token));

        var json = JsonSerializer.Serialize(resultado, JsonWeb);
        if (resultado.Ambiguidade is not null)
        {
            await EncerrarAsync(id, x => x.AguardarCartao(json), ct);
            return;
        }

        await EncerrarAsync(id, x => x.Concluir(resultado.FaturaId!.Value, resultado.ConciliacaoId!.Value, json), ct);
    }

    /// <summary>
    /// O mesmo arquivo (mesmos bytes) já abriu uma revisão nesta família: devolve a revisão existente
    /// sem ler o arquivo de novo (leitura e OCR são a parte cara).
    /// </summary>
    private async Task<bool> ReaproveitarPorHashAsync(ImportacaoFatura importacao, CancellationToken ct)
    {
        var existente = await (from s in db.Conciliacoes.AsNoTracking()
            join f in db.FaturasCartao.AsNoTracking() on s.FaturaId equals f.Id
            where s.HashArquivo == importacao.HashArquivo
                && (importacao.FaturaIdInformada == null || f.Id == importacao.FaturaIdInformada)
                && (importacao.CartaoIdInformado == null || f.CartaoId == importacao.CartaoIdInformado)
            orderby s.CreatedAtUtc descending
            select new { SessaoId = s.Id, FaturaId = f.Id, f.CartaoId, f.DataVencimento, f.Status, s.LeituraParcial, s.DiferencaLeitura, s.AvisoLeitura })
            .FirstOrDefaultAsync(ct);
        if (existente is null) return false;

        var cartao = await db.Cartoes.AsNoTracking().Where(c => c.Id == existente.CartaoId)
            .Select(c => new CartaoImportacaoResponse(c.Id, c.Nome, c.Bandeira, c.NumeroFinal, c.PagadorPadraoId)).SingleAsync(ct);
        var totalItens = await db.ItensConciliacao.AsNoTracking().CountAsync(x => x.ConciliacaoId == existente.SessaoId, ct);
        var informado = importacao.CartaoIdInformado.HasValue || importacao.FaturaIdInformada.HasValue;
        var resultado = new ResultadoAberturaRevisao(existente.FaturaId, existente.SessaoId, cartao,
            informado ? CriterioDeteccaoCartao.Informado : null, existente.DataVencimento, false, false, true,
            existente.Status.ToString(), totalItens, existente.LeituraParcial, existente.DiferencaLeitura, null,
            string.IsNullOrWhiteSpace(existente.AvisoLeitura) ? [] : [existente.AvisoLeitura!]);
        await EncerrarAsync(importacao.Id, x => x.Concluir(existente.FaturaId, existente.SessaoId, JsonSerializer.Serialize(resultado, JsonWeb)), ct);
        return true;
    }

    private async Task AtualizarAsync(Guid id, Action<ImportacaoFatura> alterar, CancellationToken ct)
    {
        var importacao = await db.ImportacoesFatura.SingleAsync(x => x.Id == id, ct);
        alterar(importacao);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Grava um estado final (ou de espera) a partir de um contexto limpo e apaga o arquivo liberado.</summary>
    private async Task EncerrarAsync(Guid id, Action<ImportacaoFatura> alterar, CancellationToken ct)
    {
        db.LimparChangeTracker();
        var importacao = await db.ImportacoesFatura.SingleAsync(x => x.Id == id, ct);
        // O cancelamento do usuário é final: o resultado do trabalhador não passa por cima dele.
        if (importacao.Cancelada) return;
        alterar(importacao);
        await db.SaveChangesAsync(ct);
        if (importacao.Status is StatusImportacaoFatura.Concluida or StatusImportacaoFatura.Falhou) senhas.Esquecer(id);
        if (importacao.ArquivoParaRemover is { } chave)
        {
            try
            {
                await arquivos.RemoverAsync(chave, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Não foi possível apagar o arquivo da importação de fatura {ImportacaoId}.", id);
            }
        }
    }

    private async Task<ImportacaoFaturaResponse> MontarAsync(ImportacaoFatura x, CancellationToken ct)
    {
        var resultado = x.ResultadoJson is null ? null : JsonSerializer.Deserialize<ResultadoAberturaRevisao>(x.ResultadoJson, JsonWeb);
        var cartao = resultado?.Cartao;
        if (cartao is null && x.CartaoIdInformado.HasValue)
        {
            cartao = await db.Cartoes.AsNoTracking().Where(c => c.Id == x.CartaoIdInformado.Value)
                .Select(c => new CartaoImportacaoResponse(c.Id, c.Nome, c.Bandeira, c.NumeroFinal, c.PagadorPadraoId)).SingleOrDefaultAsync(ct);
        }

        var status = x.Status switch
        {
            StatusImportacaoFatura.Processando => StatusImportacaoFaturaApi.Processando,
            StatusImportacaoFatura.Concluida => StatusImportacaoFaturaApi.Concluida,
            StatusImportacaoFatura.AguardandoCartao => StatusImportacaoFaturaApi.AguardandoCartao,
            StatusImportacaoFatura.AguardandoSenha => StatusImportacaoFaturaApi.AguardandoSenha,
            _ => StatusImportacaoFaturaApi.Falhou
        };

        return new ImportacaoFaturaResponse(x.Id, status, x.Etapa, x.NomeArquivo, x.FaturaId, x.ConciliacaoId,
            x.Status == StatusImportacaoFatura.AguardandoCartao ? null : cartao,
            resultado?.CriterioCartao ?? (cartao is not null && resultado is null ? CriterioDeteccaoCartao.Informado : null),
            resultado?.Vencimento, resultado?.VencimentoInferido ?? false, resultado?.FaturaCriada ?? false,
            resultado?.SessaoReutilizada ?? false, resultado?.StatusFatura, resultado?.TotalItens ?? 0,
            resultado?.LeituraParcial ?? false, resultado?.DiferencaLeitura, resultado?.Ambiguidade,
            x.ErroCodigo is null ? null : new ErroImportacaoFaturaResponse(x.ErroCodigo, x.ErroMensagem ?? string.Empty),
            resultado?.Avisos ?? [], x.CreatedAtUtc, x.UpdatedAtUtc);
    }

    private static ApplicationValidationException Erro(string campo, string mensagem) => ValidationExceptionFactory.Create(campo, mensagem);
}
