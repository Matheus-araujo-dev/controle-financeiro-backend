using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasPagar;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasPagar;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Registra uma despesa (conta a pagar) a partir de uma mensagem livre:
/// "gastei 45,90 no mercado no cartão Nubank". Usa o mesmo serviço da tela,
/// então valem as mesmas regras (fatura do cartão, liquidação, rateio).
/// </summary>
public sealed class CriarDespesaOperacao(
    PlanejadorLancamento planejador,
    ISugestaoLancamentoService sugestoes,
    IAppDbContext db,
    IContaPagarCriacaoService criacao,
    IAtomicOperation atomico) : IOperacaoAgente
{
    internal const int TamanhoMaximoDescricao = 200;
    internal const int TamanhoMaximoObservacao = 1000;
    internal const int MaximoParcelas = 120;

    public string Nome => "criar_lancamento";

    public string Titulo => "Registrar despesa";

    public string Descricao =>
        "Registra uma despesa/gasto/conta a pagar (à vista, parcelada, no cartão ou já paga). " +
        "Categoria, forma de pagamento, cartão e conta são inferidos do cadastro e do histórico do fornecedor quando não informados.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("descricao", TipoCampo.Texto, "O que foi comprado/pago (ex.: 'Mercado', 'Conta de luz').", Obrigatorio: true),
        new("valor", TipoCampo.Numero, "Valor total em reais (ex.: 45.90). Se parcelado, o total da compra.", Obrigatorio: true),
        new("recebedor", TipoCampo.Referencia, "Fornecedor/quem recebeu o dinheiro. Se não existir, é cadastrado (confirme com cadastrarRecebedor=true quando houver nomes parecidos)."),
        new("categoria", TipoCampo.Referencia, "Categoria de despesa (conta gerencial). Padrão: categoria do fornecedor ou do histórico."),
        new("formaPagamento", TipoCampo.Referencia, "Forma de pagamento (Pix, débito, cartão de crédito...)."),
        new("cartao", TipoCampo.Referencia, "Cartão de crédito usado (obrigatório quando a forma é cartão)."),
        new("contaBancaria", TipoCampo.Referencia, "Conta bancária de onde saiu/sairá o dinheiro (necessária se já foi pago fora do cartão)."),
        new("pagador", TipoCampo.Referencia, "Membro da família responsável pelo gasto."),
        new("data", TipoCampo.Data, "Data da compra/emissão (padrão: hoje). Aceita 'hoje', 'ontem', dd/MM/aaaa."),
        new("vencimento", TipoCampo.Data, "Vencimento (fora do cartão; padrão: a data da compra)."),
        new("parcelas", TipoCampo.Inteiro, "Quantidade de parcelas (padrão: 1)."),
        new("pago", TipoCampo.Booleano, "true se já foi pago (fora do cartão)."),
        new("observacao", TipoCampo.Texto, "Observação livre."),
        new("forcarProximaFatura", TipoCampo.Booleano, "true para lançar na próxima fatura quando a da data da compra já estiver paga/fechada."),
        new(PlanejadorLancamento.CampoCadastrar("recebedor"), TipoCampo.Booleano, "true para cadastrar o recebedor informado como novo fornecedor."),
        .. RecorrenciaOperacao.Campos
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var hoje = dados.Hoje;

        var descricao = dados.Texto("descricao");
        if (descricao is null)
            plano.Pendente("descricao", "O que foi comprado/pago?");
        else if (descricao.Length > TamanhoMaximoDescricao)
            plano.Pendente("descricao", $"A descrição deve ter no máximo {TamanhoMaximoDescricao} caracteres.");
        else
            plano.Definir("descricao", "Descrição", descricao, descricao, OrigemValor.Informado);

        var valor = dados.Decimal("valor");
        if (valor is null)
        {
            if (!dados.Informado("valor"))
                plano.Pendente("valor", "Qual foi o valor?");
        }
        else if (valor <= 0)
            plano.Pendente("valor", "O valor deve ser maior que zero.");
        else
            plano.Definir("valor", "Valor", Formato.Moeda(valor.Value), valor.Value, OrigemValor.Informado);

        var data = dados.Data("data") ?? hoje;
        plano.Definir("data", "Data", Formato.Data(data), data, dados.Informado("data") ? OrigemValor.Informado : OrigemValor.Padrao);

        var parcelas = dados.Inteiro("parcelas") ?? 1;
        if (parcelas is < 1 or > MaximoParcelas)
            plano.Pendente("parcelas", $"Parcelas deve ficar entre 1 e {MaximoParcelas}.");
        else if (parcelas > 1 || dados.Informado("parcelas"))
            plano.Definir("parcelas", "Parcelas",
                valor is > 0 && parcelas > 1 ? $"{parcelas}x de {Formato.Moeda(Math.Round(valor.Value / parcelas, 2))}" : parcelas.ToString(System.Globalization.CultureInfo.InvariantCulture),
                parcelas, OrigemValor.Informado);

        var observacao = dados.Texto("observacao");
        if (observacao is { Length: > TamanhoMaximoObservacao })
            plano.Pendente("observacao", $"A observação deve ter no máximo {TamanhoMaximoObservacao} caracteres.");
        else if (observacao is not null)
            plano.Definir("observacao", "Observação", observacao, observacao, OrigemValor.Informado);

        // Fornecedor primeiro: ele destrava categoria/forma/cartão pelo histórico.
        var sugestaoPorDescricao = await sugestoes.SugerirDespesaAsync(null, descricao, cancellationToken);
        var recebedor = await planejador.ResolverContraparteAsync(
            plano, dados, "recebedor", "Recebedor", "fornecedor",
            p => p.EhRecebedor ? null : $"'{p.Nome}' não está marcado como recebedor no cadastro.",
            sugestaoPorDescricao.Ocorrencias > 0 ? sugestaoPorDescricao.RecebedorId : null,
            "Para quem foi o pagamento (fornecedor/estabelecimento)? Se não estiver cadastrado, informe o nome que ele será cadastrado.",
            descricao, cancellationToken);

        var sugestao = recebedor?.Id is { } recebedorId
            ? await sugestoes.SugerirDespesaAsync(recebedorId, descricao, cancellationToken)
            : sugestaoPorDescricao;

        var categoria = await planejador.Campos.ResolverAsync(plano, dados, "categoria", "Categoria", TipoReferencia.CategoriaDespesa,
            "Em qual categoria de despesa?", cancellationToken,
            new Padrao(recebedor?.ContaGerencialDespesaId, OrigemValor.Cadastro),
            new Padrao(sugestao.ContaGerencialId, OrigemValor.Historico));

        var cartaoInformado = dados.Informado("cartao");
        var forma = await planejador.ResolverFormaPagamentoAsync(plano, dados, cartaoInformado, sugestao.FormaPagamentoId, cancellationToken);

        CartaoInfo? cartao = null;
        Guid? contaBancariaId = null;
        bool? forcarProximaFatura = false;
        var pago = dados.Booleano("pago") ?? false;
        var vencimento = data;

        if (forma is { EhCartao: true })
        {
            cartao = await planejador.ResolverCartaoAsync(plano, dados, sugestao.CartaoId, cancellationToken);
            if (cartao is not null)
                forcarProximaFatura = await planejador.PlanejarFaturaAsync(plano, dados, cartao, data, cancellationToken);
            if (pago)
                plano.Avisar("Compras no cartão são quitadas pelo pagamento da fatura; 'pago' foi ignorado.");
            pago = false;
        }
        else if (forma is not null)
        {
            if (cartaoInformado)
                plano.Pendente("formaPagamento", $"O cartão foi informado, mas a forma '{forma.Nome}' não é de cartão. Qual a forma de pagamento correta?");

            vencimento = dados.Data("vencimento") ?? data;
            if (vencimento != data || dados.Informado("vencimento"))
                plano.Definir("vencimento", "Vencimento", Formato.Data(vencimento), vencimento,
                    dados.Informado("vencimento") ? OrigemValor.Informado : OrigemValor.Padrao);

            var precisaConta = pago || forma.BaixarAutomaticamente;
            if (pago)
                plano.Definir("pago", "Já pago", Formato.SimNao(true), true, OrigemValor.Informado);
            contaBancariaId = await planejador.ResolverContaBancariaAsync(plano, dados, precisaConta,
                "De qual conta bancária saiu o dinheiro?", cancellationToken,
                new Padrao(sugestao.ContaBancariaId, OrigemValor.Historico),
                new Padrao(precisaConta ? await sugestoes.ContaBancariaMaisUsadaAsync(cancellationToken) : null, OrigemValor.Historico));
        }

        var membroPadrao = categoria is null
            ? null
            : await db.ContasGerenciais.AsNoTracking().Where(c => c.Id == categoria.Id).Select(c => c.MembroPadraoId).FirstOrDefaultAsync(cancellationToken);
        var pagador = await planejador.ResolverMembroAsync(plano, dados, "pagador", "Responsável", cancellationToken,
            new Padrao(membroPadrao, OrigemValor.Cadastro),
            new Padrao(sugestao.PagadorId, OrigemValor.Historico));

        var recorrencia = RecorrenciaOperacao.Planejar(plano, dados, forma is { EhCartao: true } ? data : vencimento, parcelas);

        plano.AdicionarPendencias(dados.ErrosFormato);
        if (!plano.Pronto || recebedor is null || categoria is null || forma is null || valor is null || descricao is null || forcarProximaFatura is null)
            return plano;

        var emissao = data <= hoje ? data : hoje;
        if (emissao != data)
            plano.Avisar($"A data {Formato.Data(data)} é futura: o lançamento fica com emissão hoje ({Formato.Data(hoje)}) e vencimento em {(forma.EhCartao ? data : vencimento).ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)}.");
        var request = new CriarContaPagarRequest(
            OrigemCompraPlanejadaId: null,
            NumeroDocumento: null,
            DataEmissao: emissao,
            PagadorId: pagador?.Id,
            RecebedorId: recebedor.Id ?? Guid.Empty,
            DataVencimento: forma.EhCartao ? data : vencimento,
            FormaPagamentoId: forma.Id,
            CartaoId: cartao?.Id,
            ContaBancariaId: contaBancariaId,
            DataLiquidacao: pago ? emissao : null,
            ValorOriginal: valor.Value,
            ValorDesconto: 0,
            ValorJuros: 0,
            ValorMulta: 0,
            QuantidadeParcelas: parcelas,
            Descricao: descricao,
            Observacao: observacao,
            Rateios: [new RateioRequest(categoria.Id, valor.Value)],
            Recorrencia: recorrencia,
            DataCompra: forma.EhCartao ? data : null,
            ForcarProximaFatura: forcarProximaFatura.Value);

        plano.Comando = new ComandoDespesa(request, recebedor.Nova ? recebedor.Nome : null);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var comando = (ComandoDespesa)plano.Comando!;

        var conta = await atomico.ExecutarAsync(async () =>
        {
            var request = comando.Request;
            if (comando.NovoRecebedor is { } nome)
            {
                var pessoa = Pessoa.Criar(nome, TipoPessoa.Juridica, null, null, null,
                    "Cadastrado pelo assistente financeiro", [], ativo: true,
                    ehPagador: false, ehRecebedor: true,
                    contaGerencialDespesaId: request.Rateios.First().ContaGerencialId);
                db.Pessoas.Add(pessoa);
                await db.SaveChangesAsync(cancellationToken);
                planejador.Campos.Resolver.Invalidar(TipoReferencia.Pessoa);
                request = request with { RecebedorId = pessoa.Id };
            }

            return await criacao.CriarAsync(request, OrigemLancamento.AgenteIA, cancellationToken);
        }, cancellationToken);

        return new
        {
            id = conta.Id,
            descricao = conta.Descricao,
            recebedor = conta.RecebedorNome,
            recebedorCadastrado = comando.NovoRecebedor is not null,
            valorTotal = comando.Request.ValorOriginal,
            parcelas = conta.QuantidadeParcelas,
            valorParcela = conta.ValorLiquido,
            primeiroVencimento = conta.DataVencimento,
            status = conta.StatusNome,
            cartao = conta.CartaoNome,
            faturaCompetencia = conta.CompetenciaFaturaCartao,
            contaBancaria = conta.ContaBancariaNome,
            liquidada = conta.DataLiquidacao.HasValue,
            recorrencia = conta.Recorrencia is { } regra
                ? (object)new { id = regra.Id, diaVencimento = regra.DiaOrdemMensal, dataInicio = regra.DataInicio, dataFim = regra.DataFim, ativa = regra.Ativa }
                : null
        };
    }

    internal sealed record ComandoDespesa(CriarContaPagarRequest Request, string? NovoRecebedor);
}
