using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.Common.Validation;
using ControleFinanceiro.Contracts.Financeiro.ImportacaoFatura;
using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ControleFinanceiro.Application.Financeiro.Importacao;

public sealed class ImportacaoFaturaService(
    IAppDbContext db,
    ILogger<ImportacaoFaturaService> logger,
    IPdfFaturaReader pdfReader)
{
    public async Task<ImportacaoFaturaPreviewResponse> GerarPreviewAsync(
        Guid cartaoId,
        Stream arquivoStream,
        string nomeArquivo,
        Guid familiaId,
        CancellationToken cancellationToken)
    {
        var ext = Path.GetExtension(nomeArquivo).ToLowerInvariant();

        CsvFaturaParser.ParseResult parseResult;
        if (ext == ".pdf")
        {
            parseResult = await pdfReader.ParseAsync(arquivoStream, cancellationToken);
        }
        else if (ext == ".ofx")
        {
            using var buffer = new MemoryStream();
            await arquivoStream.CopyToAsync(buffer, cancellationToken);
            parseResult = OfxFaturaParser.Parse(OfxTransacoesReader.Decodificar(buffer.ToArray()));
        }
        else
        {
            using var reader = new StreamReader(arquivoStream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var conteudo = await reader.ReadToEndAsync(cancellationToken);
            parseResult = CsvFaturaParser.Parse(conteudo);
        }

        if (parseResult.Itens.Count == 0)
        {
            return new ImportacaoFaturaPreviewResponse(
                [],
                0,
                0,
                parseResult.AvisoFormato ?? "Nenhum item encontrado no arquivo.");
        }

        // Compras iguais no mesmo arquivo (PDF, CSV ou OFX) são ocorrências independentes, com chaves
        // estáveis na reimportação (INT-27: em CSV/OFX as duas recebiam a mesma chave e violavam o índice único).
        var occurrences = new Dictionary<string, int>();
        var keyedItems = parseResult.Itens.Select(item =>
        {
            var key = CsvFaturaParser.GerarChave(item);
            occurrences.TryGetValue(key, out var count);
            occurrences[key] = ++count;
            if (count > 1) key += $"-{count}";
            return (Item: item, Key: key);
        }).ToArray();
        var chaves = keyedItems
            .Select(i => $"{cartaoId}|{i.Key}")
            .ToHashSet();

        var jaImportadas = await db.ContasPagar
            .AsNoTracking()
            .Where(cp => cp.CartaoId == cartaoId
                      && cp.ChaveSerieImportacaoCartao != null
                      && chaves.Contains(cp.ChaveSerieImportacaoCartao))
            .Select(cp => cp.ChaveSerieImportacaoCartao!)
            .ToListAsync(cancellationToken);

        var jaImportadasSet = jaImportadas.ToHashSet();

        var cartao = await db.Cartoes.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == cartaoId, cancellationToken);
        // Alinhado por posição com keyedItems (CSV/OFX podem repetir a mesma chave no arquivo).
        var analisados = keyedItems
            .Select(e => jaImportadasSet.Contains($"{cartaoId}|{e.Key}")
                ? null
                : new ItemAnalise(e.Item.DataTransacao, e.Item.Valor, e.Item.NumeroParcela,
                    e.Item.DataVencimentoFatura, $"{cartaoId}|{e.Key}"))
            .ToArray();
        var analise = await AnalisarItensAsync(
            cartaoId, cartao, analisados.OfType<ItemAnalise>().ToList(), cancellationToken);

        var itens = keyedItems.Select((entry, indice) =>
        {
            var i = entry.Item;
            var chave = entry.Key;
            var chaveCompleta = $"{cartaoId}|{chave}";
            var pendente = analisados[indice];
            return new ImportacaoFaturaItemPreview(
                i.DataTransacao,
                i.Descricao,
                i.Valor,
                jaImportadasSet.Contains(chaveCompleta),
                chave, i.DataVencimentoFatura, i.NumeroParcela, i.QuantidadeParcelas,
                PossivelDuplicata: pendente is not null && analise.PossiveisDuplicatas.Contains(pendente),
                FaturaFechada: pendente is not null && analise.EmFaturaFechada.Contains(pendente));
        }).ToList();

        var novos = itens.Where(i => !i.JaImportado && !i.PossivelDuplicata && !i.FaturaFechada).ToList();

        return new ImportacaoFaturaPreviewResponse(
            itens,
            novos.Sum(i => i.Valor),
            novos.Count,
            parseResult.AvisoFormato);
    }

    public async Task<ConfirmarImportacaoFaturaResponse> ConfirmarAsync(
        ConfirmarImportacaoFaturaRequest request,
        Guid familiaId,
        CancellationToken cancellationToken)
    {
        var cartao = await db.Cartoes
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.CartaoId && c.FamiliaId == familiaId, cancellationToken);

        if (cartao is null)
            throw ValidationExceptionFactory.Create("CartaoId", "Cartao nao encontrado.");

        // SEG-17: os itens vêm do cliente, não do preview. Valor negativo é estorno (crédito na fatura,
        // gravado com sinal pelo RateioPlano.CreateSigned); zero não é lançamento. A forma informada
        // precisa ser de cartão desta família.
        if (request.Itens.Any(i => i.Valor == 0))
            throw ValidationExceptionFactory.Create("Itens", "Os itens não podem ter valor zero.");

        if (request.FormaPagamentoId is { } formaInformada
            && !await db.FormasPagamento.AsNoTracking().AnyAsync(
                f => f.Id == formaInformada && f.FamiliaId == familiaId && f.EhCartao, cancellationToken))
        {
            throw ValidationExceptionFactory.Create("FormaPagamentoId", "Forma de pagamento de cartão não encontrada.");
        }

        // Infere a forma de pagamento: usa a informada, depois a mais recente do cartão, depois qualquer EhCartao
        Guid? formaPagamentoId = request.FormaPagamentoId;
        if (formaPagamentoId is null)
        {
            var recenteFp = await db.ContasPagar
                .AsNoTracking()
                .Where(cp => cp.CartaoId == request.CartaoId)
                .OrderByDescending(cp => cp.DataEmissao)
                .Select(cp => (Guid?)cp.FormaPagamentoId)
                .FirstOrDefaultAsync(cancellationToken);

            formaPagamentoId = recenteFp
                ?? await db.FormasPagamento
                    .AsNoTracking()
                    .Where(f => f.FamiliaId == familiaId && f.EhCartao && f.Ativo)
                    .Select(f => (Guid?)f.Id)
                    .FirstOrDefaultAsync(cancellationToken);
        }

        if (formaPagamentoId is null)
            throw ValidationExceptionFactory.Create("FormaPagamentoId", "Nenhuma forma de pagamento de cartao encontrada para esta familia.");

        var recebedorValido = await db.Pessoas
            .AsNoTracking()
            .AnyAsync(
                p => p.Id == request.RecebedorPadraoId && p.FamiliaId == familiaId && p.Ativo && p.EhRecebedor,
                cancellationToken);

        if (!recebedorValido)
            throw ValidationExceptionFactory.Create("RecebedorPadraoId", "Recebedor padrao nao encontrado.");

        // Infere a conta gerencial padrão: usa a informada, depois a primeira folha de Despesa disponível
        var contaGerencialPadraoId = request.ContaGerencialPadraoId
            ?? await db.ContasGerenciais
                .AsNoTracking()
                .Where(c => c.FamiliaId == familiaId
                         && c.Ativo
                         && c.Tipo == TipoContaGerencial.Despesa
                         && !db.ContasGerenciais.Any(child => child.ContaPaiId == c.Id))
                .Select(c => (Guid?)c.Id)
                .FirstOrDefaultAsync(cancellationToken);

        if (contaGerencialPadraoId is null)
            throw ValidationExceptionFactory.Create("ContaGerencialPadraoId", "Nenhuma conta gerencial de despesa encontrada para esta familia.");

        // Compras no cartão só podem ir para contas gerenciais de despesa, analíticas e deste workspace.
        var contasGerenciaisDosItens = request.Itens
            .Select(i => i.ContaGerencialId ?? contaGerencialPadraoId.Value)
            .Append(contaGerencialPadraoId.Value)
            .ToArray();
        await ContaGerencialLancamentoValidator.ValidarContasLancaveisPorTipoAsync(
            db,
            contasGerenciaisDosItens,
            TipoContaGerencial.Despesa,
            "ContaGerencialId",
            "Conta gerencial não encontrada.",
            "Selecione uma conta gerencial analítica (sem subcontas).",
            "As compras do cartão só podem ser lançadas em contas gerenciais de despesa.",
            cancellationToken);

        var chavesCompletas = request.Itens
            .Select(i => $"{request.CartaoId}|{i.ChaveImportacao}")
            .ToList();

        var existentes = await db.ContasPagar
            .AsNoTracking()
            .Where(cp => cp.CartaoId == request.CartaoId
                      && cp.ChaveSerieImportacaoCartao != null
                      && chavesCompletas.Contains(cp.ChaveSerieImportacaoCartao))
            .Select(cp => cp.ChaveSerieImportacaoCartao!)
            .ToListAsync(cancellationToken);

        var existentesSet = existentes.ToHashSet();

        var analisados = request.Itens
            .Select(i => (Request: i, Analise: new ItemAnalise(i.DataTransacao, i.Valor, i.NumeroParcela,
                i.DataVencimentoFatura, $"{request.CartaoId}|{i.ChaveImportacao}")))
            .ToList();
        var analise = await AnalisarItensAsync(
            request.CartaoId,
            cartao,
            analisados.Where(a => !existentesSet.Contains(a.Analise.ChaveCompleta)).Select(a => a.Analise).ToList(),
            cancellationToken);

        var criadas = 0;
        var duplicadas = 0;
        var possivelmenteDuplicadas = 0;
        var emFaturaFechada = 0;

        foreach (var (item, itemAnalise) in analisados)
        {
            var chaveCompleta = itemAnalise.ChaveCompleta;

            if (existentesSet.Contains(chaveCompleta))
            {
                duplicadas++;
                continue;
            }

            if (analise.EmFaturaFechada.Contains(itemAnalise))
            {
                emFaturaFechada++;
                continue;
            }

            if (analise.PossiveisDuplicatas.Contains(itemAnalise) && !item.ImportarMesmoSeDuplicata)
            {
                possivelmenteDuplicadas++;
                continue;
            }

            var categoriaId = item.ContaGerencialId ?? contaGerencialPadraoId!.Value;

            if (item.NumeroParcela < 1 || item.QuantidadeParcelas < item.NumeroParcela || item.QuantidadeParcelas > 120)
                throw ValidationExceptionFactory.Create("Itens", "Número de parcela inválido.");
            if (item.DataVencimentoFatura.HasValue && item.DataVencimentoFatura.Value < item.DataTransacao)
                throw ValidationExceptionFactory.Create("Itens", "Vencimento da fatura anterior à compra.");
            var vencimento = item.DataVencimentoFatura ?? FaturaCartaoCompetencia.Calcular(
                item.DataTransacao, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura).DataVencimento;
            var parcelas = new[] { ContaPagar.Criar(
                numeroDocumento: null,
                dataEmissao: item.DataTransacao,
                pagadorId: null,
                recebedorId: request.RecebedorPadraoId,
                dataVencimento: vencimento,
                contaBancariaId: null,
                formaPagamentoId: formaPagamentoId.Value,
                cartaoId: request.CartaoId,
                valorOriginal: item.Valor,
                valorDesconto: 0m,
                valorJuros: 0m,
                valorMulta: 0m,
                quantidadeParcelas: item.QuantidadeParcelas,
                numeroParcela: item.NumeroParcela,
                grupoParcelamentoId: null,
                origemCompraPlanejadaId: null,
                descricao: item.Descricao,
                observacao: "Importação de fatura",
                statusContaId: StatusConta.EmFaturaId,
                ehRecorrente: false,
                regraRecorrenciaId: null,
                origem: OrigemLancamento.Importacao,
                rateios:
                [
                    RateioPlano.CreateSigned(categoriaId, item.Valor)
                ],
                dataCompra: item.DataTransacao) };

            foreach (var parcela in parcelas)
            {
                parcela.DefinirChaveSerieImportacaoCartao(chaveCompleta);
                parcela.AtribuirFamilia(familiaId);
                db.ContasPagar.Add(parcela);
                db.RateiosContaGerencial.AddRange(parcela.Rateios);
            }

            // A mesma chave repetida no pedido é a mesma compra: só a primeira é criada.
            existentesSet.Add(chaveCompleta);
            criadas++;
        }

        if (criadas > 0)
            await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Importação de fatura: {Criadas} criadas, {Duplicadas} duplicadas, {PossiveisDuplicatas} possíveis duplicatas, {EmFaturaFechada} em fatura fechada (cartão {CartaoId})",
            criadas, duplicadas, possivelmenteDuplicadas, emFaturaFechada, request.CartaoId);

        return new ConfirmarImportacaoFaturaResponse(criadas, duplicadas, possivelmenteDuplicadas, emFaturaFechada);
    }

    private sealed record ItemAnalise(
        DateOnly DataTransacao,
        decimal Valor,
        int NumeroParcela,
        DateOnly? DataVencimentoFatura,
        string ChaveCompleta);

    private sealed record ResultadoAnalise(
        HashSet<ItemAnalise> PossiveisDuplicatas,
        HashSet<ItemAnalise> EmFaturaFechada);

    /// <summary>
    /// INT-07: além da chave de importação, cruza cada item com as contas já lançadas no cartão
    /// (manuais, recorrentes ou importadas por outro formato) e com as faturas fechadas/pagas.
    /// O casamento é um-para-um: duas compras iguais no arquivo contra uma lançada geram uma só duplicata.
    /// </summary>
    private async Task<ResultadoAnalise> AnalisarItensAsync(
        Guid cartaoId,
        Cartao? cartao,
        IReadOnlyList<ItemAnalise> itens,
        CancellationToken cancellationToken)
    {
        var resultado = new ResultadoAnalise(
            new HashSet<ItemAnalise>(ReferenceEqualityComparer.Instance),
            new HashSet<ItemAnalise>(ReferenceEqualityComparer.Instance));
        if (itens.Count == 0)
            return resultado;

        if (cartao is not null)
        {
            var faturasBloqueadas = await db.FaturasCartao.AsNoTracking()
                .Where(f => f.CartaoId == cartaoId
                         && (f.Status == StatusFaturaCartao.Fechada || f.Status == StatusFaturaCartao.Paga))
                .Select(f => new { f.Competencia, f.DataVencimento })
                .ToListAsync(cancellationToken);

            if (faturasBloqueadas.Count > 0)
            {
                foreach (var item in itens)
                {
                    var competencia = item.DataVencimentoFatura.HasValue
                        ? FaturaCartaoCompetencia.CalcularPorDataVencimento(
                            item.DataVencimentoFatura.Value, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura)
                        : FaturaCartaoCompetencia.Calcular(
                            item.DataTransacao, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura);
                    var vencimento = item.DataVencimentoFatura ?? competencia.DataVencimento;
                    if (faturasBloqueadas.Exists(f => f.DataVencimento == vencimento || f.Competencia == competencia.Competencia))
                        resultado.EmFaturaFechada.Add(item);
                }
            }
        }

        var inicio = itens.Min(i => i.DataTransacao).AddDays(-1);
        var fim = itens.Max(i => i.DataTransacao).AddDays(1);
        var chaves = itens.Select(i => i.ChaveCompleta).ToList();
        var candidatas = await db.ContasPagar.AsNoTracking()
            .Where(cp => cp.CartaoId == cartaoId
                      && cp.StatusContaId != StatusConta.CanceladaId
                      && (cp.ChaveSerieImportacaoCartao == null || !chaves.Contains(cp.ChaveSerieImportacaoCartao))
                      && (cp.DataCompra ?? cp.DataEmissao) >= inicio
                      && (cp.DataCompra ?? cp.DataEmissao) <= fim)
            .Select(cp => new { cp.Id, Data = cp.DataCompra ?? cp.DataEmissao, cp.ValorOriginal, cp.NumeroParcela })
            .ToListAsync(cancellationToken);

        var usadas = new HashSet<Guid>();
        foreach (var item in itens.Where(i => !resultado.EmFaturaFechada.Contains(i)))
        {
            var match = candidatas
                .Where(c => !usadas.Contains(c.Id)
                         && c.ValorOriginal == item.Valor
                         && c.NumeroParcela == item.NumeroParcela
                         && Math.Abs(c.Data.DayNumber - item.DataTransacao.DayNumber) <= 1)
                .OrderBy(c => Math.Abs(c.Data.DayNumber - item.DataTransacao.DayNumber))
                .FirstOrDefault();
            if (match is null) continue;

            usadas.Add(match.Id);
            resultado.PossiveisDuplicatas.Add(item);
        }

        return resultado;
    }

}
