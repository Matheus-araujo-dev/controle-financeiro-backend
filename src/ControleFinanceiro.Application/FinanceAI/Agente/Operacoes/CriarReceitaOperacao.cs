using System.Globalization;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Application.FinanceAI.Tools;
using ControleFinanceiro.Application.Financeiro.ContasReceber;
using ControleFinanceiro.Contracts.Financeiro.Common;
using ControleFinanceiro.Contracts.Financeiro.ContasReceber;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Financeiro;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>
/// Registra uma receita (conta a receber): salário, reembolso de alguém,
/// venda, aluguel recebido... Usa o mesmo serviço da tela.
/// </summary>
public sealed class CriarReceitaOperacao(
    PlanejadorLancamento planejador,
    ISugestaoLancamentoService sugestoes,
    IAppDbContext db,
    IContaReceberCriacaoService criacao,
    IAtomicOperation atomico) : IOperacaoAgente
{
    public string Nome => "criar_recebimento";

    public string Titulo => "Registrar receita";

    public string Descricao =>
        "Registra uma receita/entrada/conta a receber (salário, venda, reembolso, aluguel...), já recebida ou a receber. " +
        "Categoria, forma e conta são inferidas do cadastro e do histórico do pagador quando não informadas.";

    public IReadOnlyList<CampoOperacao> Campos { get; } =
    [
        new("descricao", TipoCampo.Texto, "Do que se trata a receita (ex.: 'Salário', 'Venda bicicleta').", Obrigatorio: true),
        new("valor", TipoCampo.Numero, "Valor total em reais (ex.: 3500.00).", Obrigatorio: true),
        new("pagador", TipoCampo.Referencia, "Quem pagou/vai pagar (empresa, cliente, pessoa). Se não existir, é cadastrado (confirme com cadastrarPagador=true quando houver nomes parecidos)."),
        new("recebedor", TipoCampo.Referencia, "Membro da família que recebe o dinheiro."),
        new("categoria", TipoCampo.Referencia, "Categoria de receita (conta gerencial). Padrão: categoria do pagador ou do histórico."),
        new("formaPagamento", TipoCampo.Referencia, "Forma de recebimento (Pix, transferência, dinheiro...)."),
        new("contaBancaria", TipoCampo.Referencia, "Conta bancária onde o dinheiro entrou/entrará (necessária se já foi recebido)."),
        new("data", TipoCampo.Data, "Data de emissão/competência (padrão: hoje)."),
        new("vencimento", TipoCampo.Data, "Data prevista de recebimento (padrão: a data)."),
        new("parcelas", TipoCampo.Inteiro, "Quantidade de parcelas (padrão: 1)."),
        new("recebido", TipoCampo.Booleano, "true se o dinheiro já entrou."),
        new("observacao", TipoCampo.Texto, "Observação livre."),
        new(PlanejadorLancamento.CampoCadastrar("pagador"), TipoCampo.Booleano, "true para cadastrar o pagador informado como nova pessoa."),
        .. RecorrenciaOperacao.Campos
    ];

    public async Task<PlanoOperacao> PlanejarAsync(DadosOperacao dados, ToolContext contexto, CancellationToken cancellationToken)
    {
        var plano = new PlanoOperacao();
        var hoje = dados.Hoje;

        var descricao = dados.Texto("descricao");
        if (descricao is null)
            plano.Pendente("descricao", "Do que se trata essa receita?");
        else if (descricao.Length > CriarDespesaOperacao.TamanhoMaximoDescricao)
            plano.Pendente("descricao", $"A descrição deve ter no máximo {CriarDespesaOperacao.TamanhoMaximoDescricao} caracteres.");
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

        var vencimento = dados.Data("vencimento") ?? data;
        if (dados.Informado("vencimento"))
            plano.Definir("vencimento", "Vencimento", Formato.Data(vencimento), vencimento, OrigemValor.Informado);

        var parcelas = dados.Inteiro("parcelas") ?? 1;
        if (parcelas is < 1 or > CriarDespesaOperacao.MaximoParcelas)
            plano.Pendente("parcelas", $"Parcelas deve ficar entre 1 e {CriarDespesaOperacao.MaximoParcelas}.");
        else if (parcelas > 1 || dados.Informado("parcelas"))
            plano.Definir("parcelas", "Parcelas", parcelas.ToString(CultureInfo.InvariantCulture), parcelas, OrigemValor.Informado);

        var observacao = dados.Texto("observacao");
        if (observacao is { Length: > CriarDespesaOperacao.TamanhoMaximoObservacao })
            plano.Pendente("observacao", $"A observação deve ter no máximo {CriarDespesaOperacao.TamanhoMaximoObservacao} caracteres.");
        else if (observacao is not null)
            plano.Definir("observacao", "Observação", observacao, observacao, OrigemValor.Informado);

        var sugestaoPorDescricao = await sugestoes.SugerirReceitaAsync(null, descricao, cancellationToken);
        var pagador = await planejador.ResolverContraparteAsync(
            plano, dados, "pagador", "Pagador", "pagador",
            _ => null,
            sugestaoPorDescricao.Ocorrencias > 0 ? sugestaoPorDescricao.PagadorId : null,
            "Quem pagou (empresa/cliente/pessoa)? Se não estiver cadastrado, informe o nome que ele será cadastrado.",
            descricao, cancellationToken);

        var sugestao = pagador?.Id is { } pagadorId
            ? await sugestoes.SugerirReceitaAsync(pagadorId, descricao, cancellationToken)
            : sugestaoPorDescricao;

        var categoria = await planejador.Campos.ResolverAsync(plano, dados, "categoria", "Categoria", TipoReferencia.CategoriaReceita,
            "Em qual categoria de receita?", cancellationToken,
            new Padrao(pagador?.ContaGerencialReceitaId, OrigemValor.Cadastro),
            new Padrao(sugestao.ContaGerencialId, OrigemValor.Historico));

        var forma = await planejador.ResolverFormaPagamentoAsync(plano, dados, cartaoInformado: false, sugestao.FormaPagamentoId, cancellationToken);
        if (forma is { EhCartao: true })
            plano.Pendente("formaPagamento", $"'{forma.Nome}' é uma forma de cartão de crédito. Qual foi a forma de recebimento (Pix, transferência, dinheiro...)?");

        var recebido = dados.Booleano("recebido") ?? false;
        if (recebido)
            plano.Definir("recebido", "Já recebido", Formato.SimNao(true), true, OrigemValor.Informado);

        var precisaConta = recebido || forma is { BaixarAutomaticamente: true };
        var contaBancariaId = await planejador.ResolverContaBancariaAsync(plano, dados, precisaConta,
            "Em qual conta bancária o dinheiro entrou?", cancellationToken,
            new Padrao(sugestao.ContaBancariaId, OrigemValor.Historico),
            new Padrao(precisaConta ? await sugestoes.ContaBancariaMaisUsadaAsync(cancellationToken) : null, OrigemValor.Historico));

        var recebedor = await planejador.ResolverMembroAsync(plano, dados, "recebedor", "Recebido por", cancellationToken,
            new Padrao(sugestao.RecebedorId, OrigemValor.Historico));

        var recorrencia = RecorrenciaOperacao.Planejar(plano, dados, vencimento, parcelas);

        plano.AdicionarPendencias(dados.ErrosFormato);
        if (!plano.Pronto || pagador is null || categoria is null || forma is null || valor is null || descricao is null)
            return plano;

        var emissao = data <= hoje ? data : hoje;
        var request = new CriarContaReceberRequest(
            NumeroDocumento: null,
            DataEmissao: emissao,
            RecebedorId: recebedor?.Id,
            PagadorId: pagador.Id ?? Guid.Empty,
            DataVencimento: vencimento,
            FormaPagamentoId: forma.Id,
            CartaoId: null,
            ContaBancariaId: contaBancariaId,
            DataLiquidacao: recebido ? emissao : null,
            ValorOriginal: valor.Value,
            ValorDesconto: 0,
            ValorJuros: 0,
            ValorMulta: 0,
            QuantidadeParcelas: parcelas,
            Descricao: descricao,
            Observacao: observacao,
            Rateios: [new RateioRequest(categoria.Id, valor.Value)],
            Recorrencia: recorrencia);

        plano.Comando = new ComandoReceita(request, pagador.Nova ? pagador.Nome : null);
        return plano;
    }

    public async Task<object> ExecutarAsync(PlanoOperacao plano, ToolContext contexto, CancellationToken cancellationToken)
    {
        var comando = (ComandoReceita)plano.Comando!;

        var conta = await atomico.ExecutarAsync(async () =>
        {
            var request = comando.Request;
            if (comando.NovoPagador is { } nome)
            {
                var pessoa = Pessoa.Criar(nome, TipoPessoa.Fisica, null, null, null,
                    "Cadastrado pelo assistente financeiro", [], ativo: true,
                    ehPagador: true, ehRecebedor: false,
                    contaGerencialReceitaId: request.Rateios.First().ContaGerencialId);
                db.Pessoas.Add(pessoa);
                await db.SaveChangesAsync(cancellationToken);
                planejador.Campos.Resolver.Invalidar(TipoReferencia.Pessoa);
                request = request with { PagadorId = pessoa.Id };
            }

            return await criacao.CriarAsync(request, OrigemLancamento.AgenteIA, cancellationToken);
        }, cancellationToken);

        return new
        {
            id = conta.Id,
            descricao = conta.Descricao,
            pagador = conta.PagadorNome,
            pagadorCadastrado = comando.NovoPagador is not null,
            valorTotal = comando.Request.ValorOriginal,
            parcelas = conta.QuantidadeParcelas,
            valorParcela = conta.ValorLiquido,
            primeiroVencimento = conta.DataVencimento,
            status = conta.StatusNome,
            contaBancaria = conta.ContaBancariaNome,
            liquidada = conta.DataLiquidacao.HasValue,
            recorrencia = conta.Recorrencia is { } regra
                ? (object)new { id = regra.Id, diaVencimento = regra.DiaOrdemMensal, dataInicio = regra.DataInicio, dataFim = regra.DataFim, ativa = regra.Ativa }
                : null
        };
    }

    internal sealed record ComandoReceita(CriarContaReceberRequest Request, string? NovoPagador);
}
