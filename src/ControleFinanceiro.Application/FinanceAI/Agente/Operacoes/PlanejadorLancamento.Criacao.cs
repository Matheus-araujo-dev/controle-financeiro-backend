using System.Globalization;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>Desconto/juros/multa e o líquido resultante (original − desconto + juros + multa).</summary>
public sealed record ComponentesValor(decimal Desconto, decimal Juros, decimal Multa, decimal? Liquido);

/// <summary>Divisão resolvida: uma conta por pessoa, valores somando o valor original.</summary>
public sealed record DivisaoPlanejada(IReadOnlyList<Guid> PessoaIds, IReadOnlyList<decimal> Valores, IReadOnlyList<string>? Nomes = null);

/// <summary>
/// Campos de criação que a tela expõe e o MCP não expunha (paridade MCP × telas):
/// desconto/juros/multa, rateio múltiplo por categoria (valor ou percentual),
/// divisão entre pagadores, número do documento, conta vinculada de origem e
/// forma da baixa. Só planeja/valida para o resumo; a gravação continua nos
/// mesmos serviços de criação da tela, com as mesmas regras e bloqueios.
/// </summary>
public sealed partial class PlanejadorLancamento
{
    public const string CampoRateios = "rateios";
    public const string CampoDivisao = "divisaoEntrePagadores";
    public const string CampoModoDivisao = "modoDivisao";
    public const string ModoCada = "cada";
    public const string ModoUnica = "unica";

    /// <summary>
    /// Campo do schema: como gravar a divisão (conta única com cotas ou uma conta por pessoa). Não há
    /// padrão — a descrição diz quando usar cada modo e a operação pergunta quando o modo falta.
    /// </summary>
    public static CampoOperacao CampoModo(string principal, string ferramenta = "criar_lancamento") => new(CampoModoDivisao, TipoCampo.Texto,
        $"Obrigatório com '{CampoDivisao}' (sem padrão: escolha pelo caso). \"{ModoUnica}\" = UMA conta (no {principal} informado, ou no primeiro da divisão) " +
        "com a cota de cada participante: use para valor compartilhado que é UMA cobrança/um título só (mercado, aluguel, internet, assinatura, " +
        "conta de luz dividida); é baixada uma vez, aceita parcelas e recorrência, e os relatórios por pessoa contam a cota de cada um. " +
        $"\"{ModoCada}\" = uma conta separada para cada pessoa: use SÓ quando cada pessoa tem de fato a sua própria conta/cobrança, " +
        "baixada separadamente; não aceita recorrência. " +
        $"Detalhes: consultar_manual('{ferramenta}', 'divisao').",
        Valores: [ModoUnica, ModoCada]);

    /// <summary>Pergunta feita quando a divisão vem sem modo: "unica" primeiro, com a explicação de cada um.</summary>
    public const string PerguntaModoDivisao =
        "Como registrar a divisão? \"unica\": UMA conta com a cota de cada participante — o caso comum de valor compartilhado " +
        "pago/recebido como uma cobrança só (baixa uma vez; aceita parcelas e recorrência). \"cada\": uma conta separada para cada pessoa — " +
        "só quando cada um tem de fato a sua própria conta/cobrança (não aceita recorrência). Se o usuário não disse, pergunte a ele.";

    public const int TamanhoMaximoNumeroDocumento = Financeiro.Common.RegrasLancamentoConta.TamanhoMaximoNumeroDocumento;

    public const string CampoMesmoAssim = "criarMesmoAssim";

    public static readonly CampoOperacao CampoCriarMesmoAssim = new(CampoMesmoAssim, TipoCampo.Booleano,
        "true para criar mesmo havendo conta em aberto parecida (mesma descrição, vencimento, valor e pessoa). " +
        "A prévia mostra as contas parecidas; só confirme depois de o usuário dizer que não é duplicata.");

    /// <summary>
    /// Aviso de duplicata (mesma regra da tela/API): lista as contas parecidas na prévia e, sem
    /// criarMesmoAssim=true, deixa a pendência para o usuário decidir. Devolve false se ficou pendente.
    /// </summary>
    public static bool PlanejarDuplicidade(
        PlanoOperacao plano, IReadOnlyList<ControleFinanceiro.Contracts.Financeiro.Common.ContaDuplicadaResponse> duplicadas, bool criarMesmoAssim)
    {
        if (duplicadas.Count == 0) return true;
        var lista = string.Join("; ", duplicadas.Select(d =>
            $"{d.Descricao} — {d.PessoaNome}, {Formato.Moeda(d.ValorLiquido)}, vence {Formato.Data(d.DataVencimento)} ({d.StatusNome})"));
        plano.Avisar($"Possível duplicata: {lista}.");
        if (criarMesmoAssim)
        {
            plano.Definir(CampoMesmoAssim, "Criar mesmo assim", Formato.SimNao(true), true, OrigemValor.Informado);
            return true;
        }

        plano.Pendente(CampoMesmoAssim,
            Common.Exceptions.ContaDuplicadaException.Mensagem(duplicadas.Count),
            [new OpcaoSugerida("true", "Criar mesmo assim"), new OpcaoSugerida("false", "Não criar")]);
        return false;
    }

    /// <summary>Subcampos do rateio, compartilhados pelo schema de despesa e receita.</summary>
    public static IReadOnlyList<CampoOperacao> ItensRateio(string tipoCategoria) =>
    [
        new("categoria", TipoCampo.Referencia, $"Categoria ({tipoCategoria}) desta parte do rateio.", Obrigatorio: true),
        new("valor", TipoCampo.Numero, "Valor desta parte em reais. Informe valor em todas as partes (soma = valor líquido) OU percentual em todas (soma = 100)."),
        new("percentual", TipoCampo.Numero, "Percentual do valor líquido desta parte (ex.: 60 para 60%). A soma dos percentuais deve ser 100.")
    ];

    /// <summary>Subcampos da divisão entre pagadores, compartilhados pelo schema de despesa e receita.</summary>
    public static IReadOnlyList<CampoOperacao> ItensDivisao(string papel) =>
    [
        new("pagador", TipoCampo.Referencia, $"{papel} desta parte da divisão.", Obrigatorio: true),
        new("valor", TipoCampo.Numero, "Valor original desta parte em reais. Sem valor/percentual em nenhuma parte, divide igualmente; com valor, a soma deve fechar o valor total; com percentual, a soma deve ser 100."),
        new("percentual", TipoCampo.Numero, "Percentual do valor total desta parte (ex.: 50 para metade). A soma dos percentuais deve ser 100.")
    ];

    public static IReadOnlyList<CampoOperacao> CamposComponentes =>
    [
        new("desconto", TipoCampo.Numero, "Desconto em reais (padrão: 0). Líquido = valor − desconto + juros + multa."),
        new("juros", TipoCampo.Numero, "Juros em reais (padrão: 0)."),
        new("multa", TipoCampo.Numero, "Multa em reais (padrão: 0)."),
        new("numeroDocumento", TipoCampo.Texto, "Número do documento (nota fiscal, boleto etc.), até 50 caracteres.")
    ];

    /// <summary>Desconto/juros/multa informados (≥ 0, como na tela) e o líquido; pendência se o líquido não for positivo.</summary>
    public ComponentesValor PlanejarComponentes(PlanoOperacao plano, DadosOperacao dados, decimal? valorOriginal)
    {
        var desconto = Componente(plano, dados, "desconto", "Desconto");
        var juros = Componente(plano, dados, "juros", "Juros");
        var multa = Componente(plano, dados, "multa", "Multa");

        decimal? liquido = null;
        if (valorOriginal is > 0)
        {
            liquido = CalculoFinanceiro.ValorLiquido(valorOriginal.Value, desconto, juros, multa);
            if (liquido <= 0)
            {
                plano.Pendente("desconto",
                    $"O valor líquido (valor − desconto + juros + multa) deve ser maior que zero; com esses valores fica {Formato.Moeda(liquido.Value)}.");
                liquido = null;
            }
            else if (desconto > 0 || juros > 0 || multa > 0)
            {
                plano.Definir("valorLiquido", "Valor líquido", Formato.Moeda(liquido.Value), liquido.Value, OrigemValor.Informado);
            }
        }

        return new ComponentesValor(desconto, juros, multa, liquido);
    }

    private static decimal Componente(PlanoOperacao plano, DadosOperacao dados, string campo, string rotulo)
    {
        var valor = dados.Decimal(campo) ?? 0m;
        if (valor < 0)
        {
            plano.Pendente(campo, $"{rotulo} não pode ser negativo.");
            return 0m;
        }

        if (valor > 0 || dados.Informado(campo))
            plano.Definir(campo, rotulo, Formato.Moeda(valor), valor, OrigemValor.Informado);
        return CalculoFinanceiro.Arredondar(valor);
    }

    public string? PlanejarNumeroDocumento(PlanoOperacao plano, DadosOperacao dados)
    {
        var documento = dados.Texto("numeroDocumento");
        if (documento is null)
            return null;
        if (documento.Length > TamanhoMaximoNumeroDocumento)
        {
            plano.Pendente("numeroDocumento", Financeiro.Common.RegrasLancamentoConta.MensagemNumeroDocumento);
            return null;
        }

        plano.Definir("numeroDocumento", "Nº documento", documento, documento, OrigemValor.Informado);
        return documento;
    }

    /// <summary>
    /// Rateio múltiplo por categoria: cada parte com valor (soma = líquido, regra da tela)
    /// ou com percentual (soma = 100, convertido para valores que fecham o líquido).
    /// Null quando o campo não veio ou está inválido (pendência registrada).
    /// </summary>
    public async Task<IReadOnlyList<RateioRequest>?> ResolverRateiosAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        TipoReferencia tipoCategoria,
        decimal? valorLiquido,
        CancellationToken cancellationToken)
    {
        var itens = dados.Lista(CampoRateios);
        if (itens is null)
            return null;
        if (itens.Count == 0)
        {
            if (!plano.PossuiPendencia(CampoRateios))
                plano.Pendente(CampoRateios, "Informe ao menos uma parte do rateio (categoria + valor ou percentual), ou omita 'rateios' para usar uma categoria só.");
            return null;
        }

        var partes = new List<(Guid CategoriaId, string Nome, decimal? Valor, decimal? Percentual)>();
        foreach (var item in itens)
        {
            plano.AdicionarPendencias(item.ErrosFormato.Select(e => new PendenciaCampo(CampoRateios, e.Mensagem)));
            var termo = item.Texto("categoria");
            if (termo is null)
            {
                plano.Pendente(CampoRateios, "Cada parte do rateio precisa da categoria.");
                continue;
            }

            var categoria = await ResolverItemReferenciaAsync(plano, CampoRateios, tipoCategoria, termo, cancellationToken);
            if (categoria is null)
                continue;

            partes.Add((categoria.Id, categoria.Nome, item.Decimal("valor"), item.Decimal("percentual")));
        }

        if (partes.Count != itens.Count || plano.PossuiPendencia(CampoRateios))
            return null;

        // Categoria repetida vira uma parte só, somando valor/percentual.
        var agrupadas = partes
            .GroupBy(p => p.CategoriaId)
            .Select(g => (
                CategoriaId: g.Key,
                Nome: g.First().Nome,
                Valor: g.All(p => p.Valor.HasValue) ? g.Sum(p => p.Valor!.Value) : (decimal?)null,
                Percentual: g.All(p => p.Percentual.HasValue) ? g.Sum(p => p.Percentual!.Value) : (decimal?)null,
                Misto: g.Any(p => p.Valor.HasValue) && g.Any(p => p.Percentual.HasValue)))
            .ToList();

        var valores = ConverterPartes(plano, CampoRateios,
            agrupadas.Select(p => (p.Valor, p.Percentual, p.Misto)).ToList(),
            valorLiquido, "valor líquido", obrigatorio: true);
        if (valores is null)
            return null;

        var rateios = agrupadas.Zip(valores, (p, valor) => new RateioRequest(p.CategoriaId, valor)).ToList();
        var exibicao = string.Join("; ", agrupadas.Zip(valores, (p, valor) => $"{p.Nome}: {Formato.Moeda(valor)}"));
        var impressao = string.Join(",", rateios.Select(r => $"{r.ContaGerencialId}:{r.Valor.ToString("0.00", CultureInfo.InvariantCulture)}"));
        plano.Definir(CampoRateios, "Rateio por categoria", exibicao, impressao, OrigemValor.Informado);
        return rateios;
    }

    /// <summary>
    /// Modo da divisão: com 'divisaoEntrePagadores' e sem modo, a operação pergunta (pendência) em
    /// vez de presumir uma conta por pessoa. Sem divisão, o modo é ignorado.
    /// </summary>
    public static ModoDivisaoConta? PlanejarModoDivisao(PlanoOperacao plano, DadosOperacao dados)
    {
        var texto = dados.Texto(CampoModoDivisao);
        var modo = Tools.LeitorOpcoesItemFatura.LerModoDivisao(texto);
        var comDivisao = dados.Informado(CampoDivisao);
        if (texto is not null && modo is null)
        {
            plano.Pendente(CampoModoDivisao, $"Modo de divisão inválido: use \"{ModoUnica}\" (uma conta só com a cota de cada um) ou \"{ModoCada}\" (uma conta para cada pessoa).");
            return null;
        }

        if (!comDivisao)
        {
            if (modo is not null)
                plano.Avisar("'modoDivisao' só vale com 'divisaoEntrePagadores'; foi ignorado.");
            return null;
        }

        if (modo is null)
        {
            plano.Pendente(CampoModoDivisao, PerguntaModoDivisao,
                [
                    new OpcaoSugerida(ModoUnica, "Conta única com a cota de cada participante",
                        "Valor compartilhado que é uma cobrança só; baixa uma vez; aceita parcelas e recorrência."),
                    new OpcaoSugerida(ModoCada, "Uma conta separada para cada pessoa",
                        "Só quando cada pessoa tem a própria conta/cobrança; não aceita recorrência.")
                ]);
            return null;
        }

        plano.Definir(CampoModoDivisao, "Modo da divisão",
            modo == ModoDivisaoConta.ContaUnica ? "Conta única com a cota de cada participante" : "Uma conta para cada pessoa",
            modo == ModoDivisaoConta.ContaUnica ? ModoUnica : ModoCada, OrigemValor.Informado);
        return modo;
    }

    /// <summary>
    /// Recorrência só existe na conta única: com "cada" o serviço recusaria ao gravar. A operação
    /// recusa antes, dizendo como reenviar — sem trocar o modo por conta própria.
    /// </summary>
    public static void ValidarRecorrenciaComDivisao(
        PlanoOperacao plano, DadosOperacao dados, ModoDivisaoConta? modo, bool recorrente, string ferramenta)
    {
        if (modo != ModoDivisaoConta.ContaPorPessoa || !recorrente || !dados.Informado(CampoDivisao))
            return;

        plano.Pendente(CampoModoDivisao,
            $"Recorrência não é suportada com modoDivisao \"{ModoCada}\" (uma conta separada por pessoa). Para valor compartilhado que se " +
            $"repete todo mês, reenvie com modoDivisao \"{ModoUnica}\": uma conta só com a cota de cada participante, e as ocorrências " +
            $"copiam as cotas. Se cada pessoa tem mesmo uma cobrança própria, tire a recorrência. Veja consultar_manual('{ferramenta}', 'divisao').",
            [new OpcaoSugerida(ModoUnica, "Conta única com cotas (aceita recorrência)")]);
    }

    /// <summary>
    /// Conta única: o principal é o informado (se estiver na divisão) ou o primeiro da divisão; o
    /// resumo mostra os participantes e as cotas.
    /// </summary>
    public static Guid DefinirParticipantesContaUnica(
        PlanoOperacao plano, DivisaoPlanejada divisao, Guid? principalInformado, string nomePrincipal)
    {
        var principal = principalInformado is { } id && divisao.PessoaIds.Contains(id) ? id : divisao.PessoaIds[0];
        var exibicao = plano.Valores.FirstOrDefault(v => v.Campo == CampoDivisao)?.Exibicao;
        if (exibicao is not null)
            plano.Definir(CampoDivisao, "Participantes (cotas)", exibicao,
                plano.Valores.First(v => v.Campo == CampoDivisao).Impressao, OrigemValor.Informado);
        var nome = divisao.Nomes is { } nomes ? nomes[divisao.PessoaIds.ToList().IndexOf(principal)] : principal.ToString();
        plano.Definir("principalDivisao", $"Conta única no {nomePrincipal}", nome, principal, OrigemValor.Padrao);
        return principal;
    }

    /// <summary>
    /// Divisão entre pagadores: uma conta por pessoa (PagadoresAdicionaisIds da tela).
    /// Sem valor/percentual divide igualmente; com valor a soma fecha o valor original;
    /// com percentual a soma é 100. Null quando o campo não veio ou está inválido.
    /// </summary>
    public async Task<DivisaoPlanejada?> ResolverDivisaoAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        decimal? valorOriginal,
        Func<PessoaResumo, string?> ehValida,
        CancellationToken cancellationToken)
    {
        var itens = dados.Lista(CampoDivisao);
        if (itens is null)
            return null;
        if (itens.Count < 2)
        {
            if (!plano.PossuiPendencia(CampoDivisao))
                plano.Pendente(CampoDivisao, "A divisão precisa de pelo menos 2 pagadores, ou omita 'divisaoEntrePagadores' para um pagador só.");
            return null;
        }

        var partes = new List<(Guid PessoaId, string Nome, decimal? Valor, decimal? Percentual)>();
        foreach (var item in itens)
        {
            plano.AdicionarPendencias(item.ErrosFormato.Select(e => new PendenciaCampo(CampoDivisao, e.Mensagem)));
            var termo = item.Texto("pagador");
            if (termo is null)
            {
                plano.Pendente(CampoDivisao, "Cada parte da divisão precisa do pagador.");
                continue;
            }

            var pessoa = await ResolverItemReferenciaAsync(plano, CampoDivisao, TipoReferencia.Pessoa, termo, cancellationToken);
            var resumo = pessoa is null ? null : await ObterPessoaAsync(pessoa.Id, cancellationToken);
            if (resumo is null || !resumo.Ativo)
            {
                if (pessoa is not null)
                    plano.Pendente(CampoDivisao, $"'{termo}' não é uma pessoa ativa cadastrada; na divisão só entram pessoas já cadastradas.");
                continue;
            }

            if (ehValida(resumo) is { } motivo)
            {
                plano.Pendente(CampoDivisao, motivo);
                continue;
            }

            partes.Add((resumo.Id, resumo.Nome, item.Decimal("valor"), item.Decimal("percentual")));
        }

        if (partes.Count != itens.Count || plano.PossuiPendencia(CampoDivisao))
            return null;

        if (partes.Select(p => p.PessoaId).Distinct().Count() != partes.Count)
        {
            plano.Pendente(CampoDivisao, "O mesmo pagador aparece mais de uma vez na divisão; junte as partes dele numa só.");
            return null;
        }

        var valores = ConverterPartes(plano, CampoDivisao,
            partes.Select(p => (p.Valor, p.Percentual, Misto: p.Valor.HasValue && p.Percentual.HasValue)).ToList(),
            valorOriginal, "valor total", obrigatorio: false);
        if (valores is null)
            return null;

        var exibicao = string.Join("; ", partes.Zip(valores, (p, valor) => $"{p.Nome}: {Formato.Moeda(valor)}"));
        var impressao = string.Join(",", partes.Zip(valores,
            (p, valor) => $"{p.PessoaId}:{valor.ToString("0.00", CultureInfo.InvariantCulture)}"));
        plano.Definir(CampoDivisao, "Divisão entre pagadores", exibicao, impressao, OrigemValor.Informado);
        return new DivisaoPlanejada(partes.Select(p => p.PessoaId).ToList(), valores, partes.Select(p => p.Nome).ToList());
    }

    /// <summary>
    /// Converte partes em valores que fecham o total: por valor (soma exata), por
    /// percentual (soma 100; arredondamento na última parte) ou igualmente em centavos.
    /// </summary>
    private static IReadOnlyList<decimal>? ConverterPartes(
        PlanoOperacao plano,
        string campo,
        IReadOnlyList<(decimal? Valor, decimal? Percentual, bool Misto)> partes,
        decimal? total,
        string rotuloTotal,
        bool obrigatorio)
    {
        if (total is null)
            return null;

        if (partes.Any(p => p.Misto) || (partes.Any(p => p.Valor.HasValue) && partes.Any(p => p.Percentual.HasValue)))
        {
            plano.Pendente(campo, "Use só valor OU só percentual em todas as partes, sem misturar.");
            return null;
        }

        if (partes.All(p => p.Valor.HasValue))
        {
            var valores = partes.Select(p => CalculoFinanceiro.Arredondar(p.Valor!.Value)).ToList();
            if (valores.Any(v => v <= 0))
            {
                plano.Pendente(campo, "Cada parte deve ter valor maior que zero.");
                return null;
            }

            if (valores.Sum() != total.Value)
            {
                plano.Pendente(campo,
                    $"A soma das partes ({Formato.Moeda(valores.Sum())}) deve fechar exatamente o {rotuloTotal} ({Formato.Moeda(total.Value)}).");
                return null;
            }

            return valores;
        }

        if (partes.All(p => p.Percentual.HasValue))
        {
            var percentuais = partes.Select(p => p.Percentual!.Value).ToList();
            if (percentuais.Any(p => p <= 0 || p > 100))
            {
                plano.Pendente(campo, "Cada percentual deve ficar entre 0 e 100 (sem ser zero).");
                return null;
            }

            if (CalculoFinanceiro.Arredondar(percentuais.Sum()) != 100m)
            {
                plano.Pendente(campo,
                    $"A soma dos percentuais deve ser 100%; com os informados fica {percentuais.Sum().ToString("0.##", CultureInfo.InvariantCulture)}%.");
                return null;
            }

            var valores = new List<decimal>(partes.Count);
            var acumulado = 0m;
            for (var i = 0; i < percentuais.Count - 1; i++)
            {
                var valor = CalculoFinanceiro.Arredondar(total.Value * percentuais[i] / 100m);
                acumulado += valor;
                valores.Add(valor);
            }

            valores.Add(total.Value - acumulado);
            if (valores.Any(v => v <= 0))
            {
                plano.Pendente(campo, "Uma das partes ficou com valor zero ou negativo depois do arredondamento; ajuste os percentuais.");
                return null;
            }

            return valores;
        }

        if (partes.Any(p => p.Valor.HasValue || p.Percentual.HasValue))
        {
            plano.Pendente(campo, "Informe valor (ou percentual) em todas as partes, ou em nenhuma para dividir igualmente.");
            return null;
        }

        if (obrigatorio)
        {
            plano.Pendente(campo, $"Cada parte precisa de valor ou percentual, fechando o {rotuloTotal}.");
            return null;
        }

        // Divisão igual em centavos, a mesma distribuição do serviço de criação.
        return ParcelamentoHelper.Distribuir(total.Value, partes.Count).ToList();
    }

    /// <summary>Resolve nome/ID de um item de lista; ambiguidade/ausência vira pendência do campo da lista.</summary>
    private async Task<ItemReferencia?> ResolverItemReferenciaAsync(
        PlanoOperacao plano,
        string campo,
        TipoReferencia tipo,
        string termo,
        CancellationToken cancellationToken)
    {
        var resultado = await campos.Resolver.ResolverAsync(tipo, termo, cancellationToken);
        switch (resultado.Status)
        {
            case StatusResolucao.Resolvida:
                return resultado.Item;
            case StatusResolucao.Ambigua:
                plano.Pendente(campo, $"'{termo}' corresponde a mais de uma {ReferenciaResolver.DescreverTipo(tipo)}. Qual delas?",
                    ResolucaoCampos.Opcoes(resultado.Candidatos));
                return null;
            default:
                plano.Pendente(campo,
                    resultado.Candidatos.Count > 0
                        ? $"Não encontrei {ReferenciaResolver.DescreverTipo(tipo)} '{termo}'. Seria uma destas?"
                        : $"Não encontrei {ReferenciaResolver.DescreverTipo(tipo)} '{termo}'. Escolha uma das opções cadastradas.",
                    ResolucaoCampos.Opcoes(resultado.Candidatos.Count > 0
                        ? resultado.Candidatos
                        : await campos.Resolver.ListarAsync(tipo, cancellationToken)));
                return null;
        }
    }

    /// <summary>
    /// Conta vinculada de origem (ContaVinculadaOrigemId da tela): a conta contrária já
    /// existente à qual o novo lançamento fica vinculado. Bloqueia origem inexistente
    /// ou já vinculada a outro lançamento (o serviço sobrescreveria o vínculo dela).
    /// </summary>
    public async Task<Guid?> ResolverContaVinculadaOrigemAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        bool origemReceber,
        CancellationToken cancellationToken)
    {
        var termo = dados.Texto("contaVinculadaOrigemId");
        if (termo is null)
            return null;

        var tipoOrigem = origemReceber ? "conta a receber" : "conta a pagar";
        var busca = origemReceber ? "buscar_contas_a_receber" : "buscar_contas_a_pagar";
        if (!Guid.TryParse(termo, out var id))
        {
            plano.Pendente("contaVinculadaOrigemId",
                $"'{termo}' não é um ID válido. Informe o ID da {tipoOrigem} de origem (use {busca} para localizá-la).");
            return null;
        }

        var origem = origemReceber
            ? await db.ContasReceber.AsNoTracking().Where(c => c.Id == id)
                .Select(c => new { c.Descricao, c.ValorLiquido, c.ContaVinculadaId }).FirstOrDefaultAsync(cancellationToken)
            : await db.ContasPagar.AsNoTracking().Where(c => c.Id == id)
                .Select(c => new { c.Descricao, c.ValorLiquido, c.ContaVinculadaId }).FirstOrDefaultAsync(cancellationToken);
        if (origem is null)
        {
            plano.Pendente("contaVinculadaOrigemId", $"Não encontrei {tipoOrigem} com ID {id}. Use {busca} para localizar a conta de origem.");
            return null;
        }

        if (origem.ContaVinculadaId is not null)
        {
            plano.Pendente("contaVinculadaOrigemId",
                $"A {tipoOrigem} '{origem.Descricao}' já está vinculada a outro lançamento; desvincule antes ou escolha outra conta de origem.");
            return null;
        }

        plano.Definir("contaVinculadaOrigemId", "Conta vinculada de origem",
            $"{origem.Descricao} — {Formato.Moeda(origem.ValorLiquido)} ({tipoOrigem})", id, OrigemValor.Informado);
        return id;
    }

    /// <summary>
    /// Forma da baixa informada separadamente (ex.: boleto vencendo dia X, pago via Pix).
    /// Como na tela, há uma forma só no lançamento: ela é a forma do título e da baixa.
    /// </summary>
    public async Task<FormaPagamentoInfo?> ResolverFormaBaixaAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        string campo,
        string rotulo,
        CancellationToken cancellationToken)
    {
        var termo = dados.Texto(campo);
        if (termo is null)
            return null;

        var item = await ResolverItemReferenciaAsync(plano, campo, TipoReferencia.FormaPagamento, termo, cancellationToken);
        if (item is null)
            return null;

        var forma = await db.FormasPagamento.AsNoTracking().Where(f => f.Id == item.Id)
            .Select(f => new FormaPagamentoInfo(f.Id, f.Nome, f.EhCartao, f.BaixarAutomaticamente))
            .FirstOrDefaultAsync(cancellationToken);
        if (forma is null)
        {
            plano.Pendente(campo, $"Não encontrei a forma de pagamento '{termo}'.");
            return null;
        }

        if (forma.EhCartao)
        {
            plano.Pendente(campo, $"'{forma.Nome}' é forma de cartão de crédito: compra no cartão é quitada pela fatura, não por baixa direta. Qual foi a forma da baixa?");
            return null;
        }

        plano.Definir(campo, rotulo, forma.Nome, forma.Id, OrigemValor.Informado);
        return forma;
    }
}
