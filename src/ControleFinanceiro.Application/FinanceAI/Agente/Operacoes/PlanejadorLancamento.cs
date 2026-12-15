using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Application.FinanceAI.Agente.Referencias;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Application.FinanceAI.Agente.Operacoes;

/// <summary>Pessoa do outro lado do lançamento (fornecedor ou cliente), existente ou a cadastrar.</summary>
public sealed record Contraparte(
    Guid? Id,
    string Nome,
    Guid? ContaGerencialDespesaId,
    Guid? ContaGerencialReceitaId,
    bool Avulsa = false)
{
    public bool Nova => Id is null;
}

public sealed record FormaPagamentoInfo(Guid Id, string Nome, bool EhCartao, bool BaixarAutomaticamente);

public sealed record CartaoInfo(Guid Id, string Nome, int DiaFechamentoFatura, int DiaVencimentoFatura);

/// <summary>
/// Passos de planejamento comuns a despesas e receitas: contraparte (com
/// cadastro automático), membro da família, forma de pagamento, cartão/fatura
/// e conta bancária, sempre consultando o cadastro e o histórico antes de
/// perguntar.
/// </summary>
public sealed partial class PlanejadorLancamento(ResolucaoCampos campos, IAppDbContext db)
{
    public ResolucaoCampos Campos => campos;

    /// <param name="papel">Como a pessoa nova será descrita ("fornecedor", "cliente/pagador").</param>
    /// <param name="ehValida">Regra de negócio da pessoa (ex.: precisa ser recebedor).</param>
    public async Task<Contraparte?> ResolverContraparteAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        string campo,
        string rotulo,
        string papel,
        Func<PessoaResumo, string?> ehValida,
        Guid? sugestaoHistorico,
        string pergunta,
        string? termoAlternativo,
        CancellationToken cancellationToken)
    {
        // "recebedorNome"/"pagadorNome": o nome como texto livre (vira avulsa se não existir).
        var termo = dados.Texto(campo) ?? dados.Texto(campo + "Nome");
        if (termo is null)
        {
            // "Netflix 55,90": a própria descrição costuma ser o nome do fornecedor.
            if (termoAlternativo is not null
                && await campos.Resolver.ResolverAsync(TipoReferencia.Pessoa, termoAlternativo, cancellationToken) is { Status: StatusResolucao.Resolvida } porDescricao
                && await ObterPessoaAsync(porDescricao.Item!.Id, cancellationToken) is { Ativo: true } identificada
                && ehValida(identificada) is null)
            {
                plano.Definir(campo, rotulo, identificada.Nome, identificada.Id, OrigemValor.Descricao);
                return Converter(identificada);
            }

            if (sugestaoHistorico is { } sugerido && await ObterPessoaAsync(sugerido, cancellationToken) is { Ativo: true } historico
                && ehValida(historico) is null)
            {
                plano.Definir(campo, rotulo, historico.Nome, historico.Id, OrigemValor.Historico);
                return Converter(historico);
            }

            plano.Pendente(campo, pergunta);
            return null;
        }

        var resultado = await campos.Resolver.ResolverAsync(TipoReferencia.Pessoa, termo, cancellationToken);
        switch (resultado.Status)
        {
            case StatusResolucao.Resolvida:
                var pessoa = await ObterPessoaAsync(resultado.Item!.Id, cancellationToken);
                if (pessoa is null)
                {
                    plano.Pendente(campo, $"Não encontrei a pessoa '{termo}'.");
                    return null;
                }

                if (!pessoa.Avulsa && ehValida(pessoa) is { } motivo)
                {
                    plano.Pendente(campo, motivo);
                    return null;
                }

                plano.Definir(campo, rotulo, pessoa.Nome, pessoa.Id, OrigemValor.Informado);
                return Converter(pessoa);

            case StatusResolucao.Ambigua:
                plano.Pendente(campo, $"'{termo}' corresponde a mais de uma pessoa. Qual delas?",
                    ResolucaoCampos.Opcoes(resultado.Candidatos));
                return null;

            case StatusResolucao.Inativa:
                plano.Pendente(campo,
                    $"A pessoa '{resultado.Item?.Nome ?? termo}' está inativa e não pode ser usada em lançamentos. " +
                    "Reative-a no cadastro ou escolha outra pessoa ativa.",
                    ResolucaoCampos.Opcoes(resultado.Candidatos));
                return null;
        }

        var cadastrar = dados.Booleano(CampoCadastrar(campo)) == true;
        if (resultado.Candidatos.Count > 0 && !cadastrar)
        {
            plano.Pendente(campo,
                $"Não encontrei '{termo}' no cadastro. É uma destas pessoas? Se for alguém novo, reenvie com {CampoCadastrar(campo)}=true para cadastrar como {papel}.",
                ResolucaoCampos.Opcoes(resultado.Candidatos));
            return null;
        }

        var nome = NormalizarNomeNovo(termo);
        plano.Definir(campo, rotulo, $"{nome} (avulsa)", "novo:" + CorrespondenciaTexto.Normalizar(nome), OrigemValor.Informado);
        plano.Avisar($"'{nome}' não está cadastrado e será registrado como pessoa avulsa ({papel}): fica fora das opções do cadastro, " +
                     "mas aparece na busca e pode ser promovida ou mesclada depois (gerenciar_pessoa).");
        return new Contraparte(null, nome, null, null);
    }

    /// <summary>Membro da família (pessoa pagadora e recebedora). Opcional: só pergunta se o nome informado não bater.</summary>
    public async Task<PessoaResumo?> ResolverMembroAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        string campo,
        string rotulo,
        CancellationToken cancellationToken,
        params Padrao[] padroes)
    {
        var membros = await db.Pessoas.AsNoTracking()
            .Where(p => p.Ativo && p.EhPagador && p.EhRecebedor && p.Status != StatusPessoa.Avulsa)
            .OrderBy(p => p.Nome)
            .Select(p => new PessoaResumo(p.Id, p.Nome, p.Ativo, p.EhPagador, p.EhRecebedor, p.ContaGerencialDespesaId, p.ContaGerencialReceitaId, p.Status == StatusPessoa.Avulsa))
            .ToListAsync(cancellationToken);
        var opcoes = membros.Select(m => new OpcaoSugerida(m.Id.ToString(), m.Nome)).Take(ResolucaoCampos.MaximoOpcoes).ToList();

        var termo = dados.Texto(campo);
        if (termo is not null)
        {
            var resultado = await campos.Resolver.ResolverAsync(TipoReferencia.Pessoa, termo, cancellationToken);
            var membro = resultado.Status == StatusResolucao.Resolvida
                ? membros.FirstOrDefault(m => m.Id == resultado.Item!.Id)
                : null;
            if (membro is null)
            {
                plano.Pendente(campo, resultado.Status == StatusResolucao.Inativa
                    ? $"A pessoa '{resultado.Item?.Nome ?? termo}' está inativa e não pode ser usada em lançamentos. " +
                      "Reative-a no cadastro ou escolha um membro ativo."
                    : $"'{termo}' não é um membro da família. Escolha um membro.", opcoes);
                return null;
            }

            plano.Definir(campo, rotulo, membro.Nome, membro.Id, OrigemValor.Informado);
            return membro;
        }

        foreach (var padrao in padroes)
        {
            if (membros.FirstOrDefault(m => m.Id == padrao.Id) is { } sugerido)
            {
                plano.Definir(campo, rotulo, sugerido.Nome, sugerido.Id, padrao.Origem);
                return sugerido;
            }
        }

        if (membros.Count == 1)
        {
            plano.Definir(campo, rotulo, membros[0].Nome, membros[0].Id, OrigemValor.UnicaOpcao);
            return membros[0];
        }

        return null;
    }

    public async Task<FormaPagamentoInfo?> ResolverFormaPagamentoAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        bool cartaoInformado,
        Guid? sugestaoHistorico,
        CancellationToken cancellationToken)
    {
        var formas = await db.FormasPagamento.AsNoTracking()
            .Where(f => f.Ativo)
            .Select(f => new FormaPagamentoInfo(f.Id, f.Nome, f.EhCartao, f.BaixarAutomaticamente))
            .ToListAsync(cancellationToken);

        var padroes = new List<Padrao>();
        if (cartaoInformado)
        {
            // "no cartão X" já define a forma: usa a forma de cartão do histórico ou a única de cartão.
            if (formas.FirstOrDefault(f => f.Id == sugestaoHistorico && f.EhCartao) is { } historicaCartao)
                padroes.Add(new Padrao(historicaCartao.Id, OrigemValor.Historico));
            var formasCartao = formas.Where(f => f.EhCartao).ToList();
            if (formasCartao.Count == 1)
                padroes.Add(new Padrao(formasCartao[0].Id, OrigemValor.Padrao));
        }
        else
        {
            padroes.Add(new Padrao(sugestaoHistorico, OrigemValor.Historico));
        }

        var item = await campos.ResolverAsync(plano, dados, "formaPagamento", "Forma de pagamento", TipoReferencia.FormaPagamento,
            "Qual foi a forma de pagamento?", cancellationToken, [.. padroes]);
        return item is null ? null : formas.FirstOrDefault(f => f.Id == item.Id)
            ?? await db.FormasPagamento.AsNoTracking().Where(f => f.Id == item.Id)
                .Select(f => new FormaPagamentoInfo(f.Id, f.Nome, f.EhCartao, f.BaixarAutomaticamente))
                .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<CartaoInfo?> ResolverCartaoAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        Guid? sugestaoHistorico,
        CancellationToken cancellationToken)
    {
        var item = await campos.ResolverAsync(plano, dados, "cartao", "Cartão", TipoReferencia.Cartao,
            "Em qual cartão foi a compra?", cancellationToken, new Padrao(sugestaoHistorico, OrigemValor.Historico));
        if (item is null)
            return null;

        return await db.Cartoes.AsNoTracking().Where(c => c.Id == item.Id)
            .Select(c => new CartaoInfo(c.Id, c.Nome, c.DiaFechamentoFatura, c.DiaVencimentoFatura))
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Antecipa a regra da fatura: se a competência da compra já estiver paga
    /// ou fechada, pergunta se deve ir para a próxima (em vez de falhar ao gravar).
    /// </summary>
    /// <returns>Se o lançamento deve ser forçado para a próxima fatura, ou null se ainda falta decidir.</returns>
    public async Task<bool?> PlanejarFaturaAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        CartaoInfo cartao,
        DateOnly dataCompra,
        CancellationToken cancellationToken)
    {
        var competencia = FaturaCartaoCompetencia.Calcular(dataCompra, cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura);
        var status = await db.FaturasCartao.AsNoTracking()
            .Where(f => f.CartaoId == cartao.Id && f.Competencia == competencia.Competencia)
            .Select(f => (StatusFaturaCartao?)f.Status)
            .FirstOrDefaultAsync(cancellationToken);

        if (status is not (StatusFaturaCartao.Paga or StatusFaturaCartao.Fechada))
        {
            plano.Definir("fatura", "Fatura", $"{competencia.Competencia} (vence {Formato.Data(competencia.DataVencimento)})",
                competencia.Competencia, OrigemValor.Padrao);
            return false;
        }

        var situacao = status == StatusFaturaCartao.Paga ? "paga" : "fechada";
        var proxima = FaturaCartaoCompetencia.Calcular(competencia.DataFechamento.AddDays(1), cartao.DiaFechamentoFatura, cartao.DiaVencimentoFatura);
        if (dados.Booleano("forcarProximaFatura") == true)
        {
            plano.Definir("fatura", "Fatura",
                $"{proxima.Competencia} (vence {Formato.Data(proxima.DataVencimento)}) — a fatura {competencia.Competencia} já está {situacao}",
                proxima.Competencia, OrigemValor.Informado);
            return true;
        }

        plano.Pendente("forcarProximaFatura",
            $"A fatura {competencia.Competencia} do cartão {cartao.Nome} já está {situacao}. Lançar na próxima fatura ({proxima.Competencia})?",
            [
                new OpcaoSugerida("true", $"Sim, lançar na fatura {proxima.Competencia}"),
                new OpcaoSugerida("false", "Não, cancelar e revisar a data da compra")
            ]);
        return null;
    }

    public async Task<Guid?> ResolverContaBancariaAsync(
        PlanoOperacao plano,
        DadosOperacao dados,
        bool obrigatoria,
        string pergunta,
        CancellationToken cancellationToken,
        params Padrao[] padroes)
    {
        if (!obrigatoria && !dados.Informado("contaBancaria"))
            return null;

        var item = await campos.ResolverAsync(plano, dados, "contaBancaria", "Conta bancária", TipoReferencia.ContaBancaria,
            pergunta, cancellationToken, padroes);
        return item?.Id;
    }

    public Task<PessoaResumo?> ObterPessoaAsync(Guid id, CancellationToken cancellationToken) =>
        db.Pessoas.AsNoTracking().Where(p => p.Id == id)
            .Select(p => new PessoaResumo(p.Id, p.Nome, p.Ativo, p.EhPagador, p.EhRecebedor, p.ContaGerencialDespesaId, p.ContaGerencialReceitaId, p.Status == StatusPessoa.Avulsa))
            .FirstOrDefaultAsync(cancellationToken);

    public static string CampoCadastrar(string campo) =>
        "cadastrar" + char.ToUpperInvariant(campo[0]) + campo[1..];

    private static Contraparte Converter(PessoaResumo pessoa) =>
        new(pessoa.Id, pessoa.Nome, pessoa.ContaGerencialDespesaId, pessoa.ContaGerencialReceitaId, pessoa.Avulsa);

    private static string NormalizarNomeNovo(string termo)
    {
        var nome = string.Join(' ', termo.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return nome.Length > 150 ? nome[..150] : nome;
    }
}

public sealed record PessoaResumo(
    Guid Id,
    string Nome,
    bool Ativo,
    bool EhPagador,
    bool EhRecebedor,
    Guid? ContaGerencialDespesaId,
    Guid? ContaGerencialReceitaId,
    bool Avulsa = false)
{
    public bool EhMembro => EhPagador && EhRecebedor;
}
