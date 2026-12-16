using System.Text.Json;
using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Cadastros.Pessoas;
using ControleFinanceiro.Application.Common.Persistence;
using ControleFinanceiro.Domain.Cadastros.Cartoes;
using ControleFinanceiro.Domain.Cadastros.ContasBancarias;
using ControleFinanceiro.Domain.Cadastros.ContasGerenciais;
using ControleFinanceiro.Domain.Cadastros.Pessoas;
using ControleFinanceiro.Domain.Conciliacao;
using ControleFinanceiro.Domain.Financeiro;
using ControleFinanceiro.Domain.ImportacoesWhatsapp;
using ControleFinanceiro.Domain.PlanejamentoCompras;
using Microsoft.EntityFrameworkCore;

namespace ControleFinanceiro.Infrastructure.Persistence.Pessoas;

/// <summary>
/// Junção de pessoas (cadastro duplicado ou avulsa): troca as referências da origem pela do destino
/// carregando cada registro — inclusive os que estão na lixeira — e alterando só a propriedade de
/// pessoa pelo change tracker. Assim as mudanças entram na auditoria com a origem da operação,
/// respeitam o filtro de tenant e não passam pelas regras de edição (fatura fechada): valor,
/// vencimento, status, fatura e descrição ficam como estavam.
/// <para>
/// Cobertura: <see cref="ChavesEstrangeiras"/> lista toda FK para Pessoa do modelo EF; a junção
/// recusa rodar (e o teste do modelo falha) se surgir FK nova não tratada. <see cref="ColunasJson"/>
/// lista as colunas JSON que guardam id de pessoa (sem FK); as demais colunas JSON do modelo ficam
/// em <see cref="ColunasJsonSemPessoa"/>.
/// </para>
/// </summary>
public sealed class MesclagemPessoas(AppDbContext db) : IMesclagemPessoas
{
    /// <summary>Toda FK do modelo cujo principal é Pessoa: (entidade, propriedade, rótulo).</summary>
    public static readonly IReadOnlyList<(Type Entidade, string Campo, string Rotulo)> ChavesEstrangeiras =
    [
        (typeof(ContaPagar), nameof(ContaPagar.RecebedorId), "conta(s) a pagar como recebedor"),
        (typeof(ContaPagar), nameof(ContaPagar.PagadorId), "conta(s) a pagar como pagador"),
        (typeof(ContaReceber), nameof(ContaReceber.PagadorId), "conta(s) a receber como pagador"),
        (typeof(ContaReceber), nameof(ContaReceber.RecebedorId), "conta(s) a receber como recebedor"),
        (typeof(ParticipanteConta), nameof(ParticipanteConta.PessoaId), "participação(ões) em contas divididas"),
        (typeof(Plano), nameof(Plano.RecebedorId), "plano(s) como recebedor"),
        (typeof(PlanejamentoCompra), nameof(PlanejamentoCompra.PagadorId), "compra(s) planejada(s)"),
        (typeof(ItemImportadoWhatsapp), nameof(ItemImportadoWhatsapp.PagadorId), "item(ns) de importação do WhatsApp"),
        (typeof(ContaGerencial), nameof(ContaGerencial.MembroPadraoId), "categoria(s) com membro padrão"),
        (typeof(Cartao), nameof(Cartao.RecebedorPadraoFaturaId), "cartão(ões) com recebedor padrão da fatura"),
        (typeof(Cartao), nameof(Cartao.PagadorPadraoId), "cartão(ões) com pagador padrão"),
        (typeof(ContaBancaria), nameof(ContaBancaria.ResponsavelPessoaId), "conta(s) bancária(s) com responsável"),
        (typeof(PessoaChavePix), nameof(PessoaChavePix.PessoaId), "chave(s) Pix")
    ];

    /// <summary>Colunas JSON que guardam id de pessoa (sem FK).</summary>
    public static readonly IReadOnlyList<(Type Entidade, string Campo, string Rotulo)> ColunasJson =
    [
        (typeof(RegraRecorrencia), nameof(RegraRecorrencia.TemplateJson), "recorrência(s) (modelo)"),
        (typeof(RegraRecorrencia), nameof(RegraRecorrencia.ReembolsoRecorrenteJson), "reembolso(s) recorrente(s)"),
        (typeof(ItemConciliacao), nameof(ItemConciliacao.RascunhoJson), "rascunho(s) de conciliação"),
        (typeof(ItemConciliacao), nameof(ItemConciliacao.SugestaoJson), "sugestão(ões) de conciliação"),
        (typeof(MemoriaEstabelecimento), nameof(MemoriaEstabelecimento.PreferenciasJson), "memória(s) de estabelecimento")
    ];

    /// <summary>Colunas JSON revisadas que NÃO guardam id de pessoa (log, payload bruto, resultado).</summary>
    public static readonly IReadOnlyList<(string Entidade, string Campo)> ColunasJsonSemPessoa =
    [
        ("AiToolCall", "InputJson"),
        ("AiToolCall", "OutputJson"),
        ("MuseLlmSolicitacao", "RequestJson"),
        ("MuseLlmSolicitacao", "ResponseJson"),
        ("ImportacaoFatura", "ResultadoJson"),
        ("RegraRecorrencia", "CodigosPagamentoJson"),
        ("ItemImportadoWhatsapp", "PayloadSugeridoJson")
    ];

    private IQueryable<T> Todos<T>() where T : class => db.Set<T>().IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira);

    private IQueryable<T> ComPessoa<T>(string campo, Guid id) where T : class =>
        Todos<T>().Where(e => EF.Property<Guid?>(e, campo) == id);

    private IQueryable<T> ComTexto<T>(string campo, string texto) where T : class =>
        Todos<T>().Where(e => EF.Property<string?>(e, campo) != null && EF.Property<string>(e, campo).Contains(texto));

    private Task<int> ContarFkAsync(Type entidade, string campo, Guid id, CancellationToken ct) =>
        (Task<int>)typeof(MesclagemPessoas).GetMethod(nameof(ContarFkGenericoAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .MakeGenericMethod(entidade).Invoke(this, [campo, id, ct])!;

    private Task<int> ContarFkGenericoAsync<T>(string campo, Guid id, CancellationToken ct) where T : class =>
        ComPessoa<T>(campo, id).CountAsync(ct);

    private Task<int> ContarJsonAsync(Type entidade, string campo, string texto, CancellationToken ct) =>
        (Task<int>)typeof(MesclagemPessoas).GetMethod(nameof(ContarJsonGenericoAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .MakeGenericMethod(entidade).Invoke(this, [campo, texto, ct])!;

    private Task<int> ContarJsonGenericoAsync<T>(string campo, string texto, CancellationToken ct) where T : class =>
        ComTexto<T>(campo, texto).CountAsync(ct);

    /// <summary>FKs para Pessoa no modelo que a junção não trata (deve ser vazio).</summary>
    public static IReadOnlyList<string> ChavesNaoTratadas(Microsoft.EntityFrameworkCore.Metadata.IModel model)
    {
        var pessoa = model.FindEntityType(typeof(Pessoa))!;
        var tratadas = ChavesEstrangeiras.Select(x => $"{x.Entidade.Name}.{x.Campo}").ToHashSet(StringComparer.Ordinal);
        return model.GetEntityTypes()
            .SelectMany(t => t.GetForeignKeys())
            .Where(fk => fk.PrincipalEntityType == pessoa)
            .Select(fk => $"{fk.DeclaringEntityType.ClrType.Name}.{string.Join("+", fk.Properties.Select(p => p.Name))}")
            .Where(nome => !tratadas.Contains(nome))
            .Distinct()
            .ToList();
    }

    private void GarantirModeloCoberto()
    {
        var faltando = ChavesNaoTratadas(db.Model);
        if (faltando.Count > 0)
            throw new InvalidOperationException(
                $"A junção de pessoas não trata as referências {string.Join(", ", faltando)}; nada foi alterado.");
    }

    public async Task<ContagemVinculosPessoa> ContarAsync(Guid pessoaId, CancellationToken cancellationToken)
    {
        var id = pessoaId;
        var texto = id.ToString();
        return new ContagemVinculosPessoa(
            await Todos<ContaPagar>().CountAsync(x => x.RecebedorId == id || x.PagadorId == id, cancellationToken),
            await Todos<ContaReceber>().CountAsync(x => x.PagadorId == id || x.RecebedorId == id, cancellationToken),
            await Todos<ParticipanteConta>().CountAsync(x => x.PessoaId == id, cancellationToken),
            await Todos<RegraRecorrencia>().CountAsync(x => x.TemplateJson.Contains(texto), cancellationToken),
            await Todos<Plano>().CountAsync(x => x.RecebedorId == id, cancellationToken),
            await Todos<PlanejamentoCompra>().CountAsync(x => x.PagadorId == id, cancellationToken),
            await Todos<ItemImportadoWhatsapp>().CountAsync(x => x.PagadorId == id, cancellationToken),
            await Todos<ContaGerencial>().CountAsync(x => x.MembroPadraoId == id, cancellationToken),
            await Todos<Cartao>().CountAsync(x => x.RecebedorPadraoFaturaId == id || x.PagadorPadraoId == id, cancellationToken),
            await Todos<ItemConciliacao>().CountAsync(
                x => (x.RascunhoJson != null && x.RascunhoJson.Contains(texto)) ||
                     (x.SugestaoJson != null && x.SugestaoJson.Contains(texto)), cancellationToken),
            await Todos<MemoriaEstabelecimento>().CountAsync(x => x.PreferenciasJson.Contains(texto), cancellationToken),
            await db.PessoasChavesPix.CountAsync(x => x.PessoaId == id, cancellationToken),
            await Todos<ContaBancaria>().CountAsync(x => x.ResponsavelPessoaId == id, cancellationToken),
            await Todos<RegraRecorrencia>().CountAsync(
                x => x.ReembolsoRecorrenteJson != null && x.ReembolsoRecorrenteJson.Contains(texto), cancellationToken));
    }

    public async Task<AnaliseMesclagemPessoa> AnalisarAsync(Guid origemId, Guid destinoId, CancellationToken cancellationToken)
    {
        GarantirModeloCoberto();
        var origemTexto = origemId.ToString();
        var destinoTexto = destinoId.ToString();

        var referencias = new List<ReferenciaPessoaEncontrada>();
        foreach (var (entidade, campo, rotulo) in ChavesEstrangeiras)
        {
            var n = await ContarFkAsync(entidade, campo, origemId, cancellationToken);
            if (n > 0) referencias.Add(new ReferenciaPessoaEncontrada(entidade.Name, campo, rotulo, n));
        }

        foreach (var (entidade, campo, rotulo) in ColunasJson)
        {
            var n = await ContarJsonAsync(entidade, campo, origemTexto, cancellationToken);
            if (n > 0) referencias.Add(new ReferenciaPessoaEncontrada(entidade.Name, campo, rotulo, n));
        }

        var conflitos = new List<ConflitoMesclagemPessoa>();

        // Participações: as duas pessoas na mesma conta dividida somariam as cotas — o usuário decide.
        var participacoesOrigem = await Todos<ParticipanteConta>().AsNoTracking()
            .Where(x => x.PessoaId == origemId).Select(x => new { x.ContaPagarId, x.ContaReceberId }).ToListAsync(cancellationToken);
        var participacoesDestino = await Todos<ParticipanteConta>().AsNoTracking()
            .Where(x => x.PessoaId == destinoId).Select(x => new { x.ContaPagarId, x.ContaReceberId }).ToListAsync(cancellationToken);
        var emComum = participacoesOrigem.Count(p => participacoesDestino.Any(d =>
            (p.ContaPagarId != null && d.ContaPagarId == p.ContaPagarId) ||
            (p.ContaReceberId != null && d.ContaReceberId == p.ContaReceberId)));
        if (emComum > 0)
            conflitos.Add(new ConflitoMesclagemPessoa("participacao",
                $"As duas pessoas participam de {emComum} conta(s) dividida(s) em comum; ajuste a divisão antes de mesclar.", true));

        // Recorrência e reembolso recorrente com as duas pessoas na mesma lista: mudaria a divisão.
        var regras = await Todos<RegraRecorrencia>().AsNoTracking()
            .Where(x => x.TemplateJson.Contains(origemTexto) ||
                        (x.ReembolsoRecorrenteJson != null && x.ReembolsoRecorrenteJson.Contains(origemTexto)))
            .Select(x => new { x.TemplateJson, x.ReembolsoRecorrenteJson })
            .ToListAsync(cancellationToken);
        var regrasDuplicadas = regras.Count(r =>
            TrocarNoJson(r.TemplateJson, origemTexto, destinoTexto, deduplicar: false).Duplicou ||
            (r.ReembolsoRecorrenteJson is not null &&
             TrocarNoJson(r.ReembolsoRecorrenteJson, origemTexto, destinoTexto, deduplicar: false).Duplicou));
        if (regrasDuplicadas > 0)
            conflitos.Add(new ConflitoMesclagemPessoa("recorrencia",
                $"{regrasDuplicadas} recorrência(s)/reembolso(s) recorrente(s) já listam as duas pessoas juntas; ajuste a divisão antes de mesclar.", true));

        // Chaves Pix repetidas: fica a do destino; a da origem é descartada.
        var chavesDestino = await db.PessoasChavesPix.AsNoTracking().Where(x => x.PessoaId == destinoId).ToListAsync(cancellationToken);
        var chavesOrigem = await db.PessoasChavesPix.AsNoTracking().Where(x => x.PessoaId == origemId).ToListAsync(cancellationToken);
        foreach (var chave in chavesOrigem.Where(c => chavesDestino.Any(d => d.Tipo == c.Tipo && d.Chave == c.Chave)))
            conflitos.Add(new ConflitoMesclagemPessoa("chave_pix",
                $"Chave Pix {chave.Chave} já existe no destino: fica a do destino e a da origem é descartada.", false));
        if (DestinoTemPadrao(chavesDestino) && chavesOrigem.Any(c => c.Padrao &&
                !chavesDestino.Any(d => d.Tipo == c.Tipo && d.Chave == c.Chave)))
            conflitos.Add(new ConflitoMesclagemPessoa("chave_pix_padrao",
                "O destino já tem chave Pix padrão: ela continua padrão e a padrão da origem passa a ser comum.", false));

        // Categorias padrão da própria pessoa: o destino mantém as suas; vazias recebem as da origem.
        var pessoas = await db.Pessoas.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira).AsNoTracking()
            .Where(p => p.Id == origemId || p.Id == destinoId)
            .Select(p => new { p.Id, p.ContaGerencialDespesaId, p.ContaGerencialReceitaId })
            .ToListAsync(cancellationToken);
        var o = pessoas.SingleOrDefault(p => p.Id == origemId);
        var d = pessoas.SingleOrDefault(p => p.Id == destinoId);
        if (o is not null && d is not null)
        {
            if (o.ContaGerencialDespesaId is not null && d.ContaGerencialDespesaId is not null && o.ContaGerencialDespesaId != d.ContaGerencialDespesaId)
                conflitos.Add(new ConflitoMesclagemPessoa("categoria_padrao",
                    "Categoria padrão de despesa diferente: fica a do destino e a da origem é descartada.", false));
            if (o.ContaGerencialReceitaId is not null && d.ContaGerencialReceitaId is not null && o.ContaGerencialReceitaId != d.ContaGerencialReceitaId)
                conflitos.Add(new ConflitoMesclagemPessoa("categoria_padrao",
                    "Categoria padrão de receita diferente: fica a do destino e a da origem é descartada.", false));
        }

        // Memória/conciliação com as duas pessoas na mesma lista: vira uma só (sem duplicar).
        var memorias = await Todos<MemoriaEstabelecimento>().AsNoTracking()
            .Where(x => x.PreferenciasJson.Contains(origemTexto)).Select(x => x.PreferenciasJson).ToListAsync(cancellationToken);
        var memoriasDedup = memorias.Count(m => TrocarNoJson(m, origemTexto, destinoTexto, deduplicar: false).Duplicou);
        if (memoriasDedup > 0)
            conflitos.Add(new ConflitoMesclagemPessoa("memoria_estabelecimento",
                $"{memoriasDedup} memória(s) de estabelecimento citam as duas pessoas: ficam com o destino uma vez só.", false));

        return new AnaliseMesclagemPessoa(await ContarAsync(origemId, cancellationToken), referencias, conflitos);
    }

    private static bool DestinoTemPadrao(IReadOnlyCollection<PessoaChavePix> chavesDestino) =>
        chavesDestino.Any(x => x.Padrao) || chavesDestino.Count == 1;

    public async Task MoverVinculosAsync(Guid origemId, Guid destinoId, CancellationToken cancellationToken)
    {
        GarantirModeloCoberto();
        var o = origemId;
        var origemTexto = o.ToString();
        var destinoTexto = destinoId.ToString();

        foreach (var c in await Todos<ContaPagar>().Where(x => x.RecebedorId == o || x.PagadorId == o).ToListAsync(cancellationToken))
        {
            Trocar(c, nameof(c.RecebedorId), o, destinoId);
            Trocar(c, nameof(c.PagadorId), o, destinoId);
        }

        foreach (var c in await Todos<ContaReceber>().Where(x => x.PagadorId == o || x.RecebedorId == o).ToListAsync(cancellationToken))
        {
            Trocar(c, nameof(c.PagadorId), o, destinoId);
            Trocar(c, nameof(c.RecebedorId), o, destinoId);
        }

        var participacoes = await Todos<ParticipanteConta>().Where(x => x.PessoaId == o).ToListAsync(cancellationToken);
        foreach (var p in participacoes)
        {
            var conflito = await Todos<ParticipanteConta>().AnyAsync(
                x => x.PessoaId == destinoId &&
                     ((p.ContaPagarId != null && x.ContaPagarId == p.ContaPagarId) ||
                      (p.ContaReceberId != null && x.ContaReceberId == p.ContaReceberId)),
                cancellationToken);
            if (conflito)
                throw Application.Common.Validation.ValidationExceptionFactory.Create("DestinoId",
                    "As duas pessoas participam da mesma conta dividida; ajuste a divisão antes de mesclar.");
            Trocar(p, nameof(p.PessoaId), o, destinoId);
        }

        foreach (var p in await Todos<Plano>().Where(x => x.RecebedorId == o).ToListAsync(cancellationToken))
            Trocar(p, nameof(p.RecebedorId), o, destinoId);
        foreach (var c in await Todos<PlanejamentoCompra>().Where(x => x.PagadorId == o).ToListAsync(cancellationToken))
            Trocar(c, nameof(c.PagadorId), o, destinoId);
        foreach (var i in await Todos<ItemImportadoWhatsapp>().Where(x => x.PagadorId == o).ToListAsync(cancellationToken))
            Trocar(i, nameof(i.PagadorId), o, destinoId);
        foreach (var c in await Todos<ContaGerencial>().Where(x => x.MembroPadraoId == o).ToListAsync(cancellationToken))
            Trocar(c, nameof(c.MembroPadraoId), o, destinoId);
        foreach (var c in await Todos<Cartao>().Where(x => x.RecebedorPadraoFaturaId == o || x.PagadorPadraoId == o).ToListAsync(cancellationToken))
        {
            Trocar(c, nameof(c.RecebedorPadraoFaturaId), o, destinoId);
            Trocar(c, nameof(c.PagadorPadraoId), o, destinoId);
        }

        foreach (var c in await Todos<ContaBancaria>().Where(x => x.ResponsavelPessoaId == o).ToListAsync(cancellationToken))
            Trocar(c, nameof(c.ResponsavelPessoaId), o, destinoId);

        foreach (var r in await Todos<RegraRecorrencia>()
                     .Where(x => x.TemplateJson.Contains(origemTexto) ||
                                 (x.ReembolsoRecorrenteJson != null && x.ReembolsoRecorrenteJson.Contains(origemTexto)))
                     .ToListAsync(cancellationToken))
        {
            TrocarJson(r, nameof(r.TemplateJson), origemTexto, destinoTexto, deduplicar: false);
            TrocarJson(r, nameof(r.ReembolsoRecorrenteJson), origemTexto, destinoTexto, deduplicar: false);
        }

        foreach (var i in await Todos<ItemConciliacao>()
                     .Where(x => (x.RascunhoJson != null && x.RascunhoJson.Contains(origemTexto)) ||
                                 (x.SugestaoJson != null && x.SugestaoJson.Contains(origemTexto)))
                     .ToListAsync(cancellationToken))
        {
            TrocarJson(i, nameof(i.RascunhoJson), origemTexto, destinoTexto, deduplicar: true);
            TrocarJson(i, nameof(i.SugestaoJson), origemTexto, destinoTexto, deduplicar: true);
        }

        // Memória de estabelecimento: a chave é (cartão, estabelecimento), então não há duas memórias
        // para juntar; dentro da memória, listas que citam as duas pessoas ficam com o destino uma vez.
        foreach (var m in await Todos<MemoriaEstabelecimento>().Where(x => x.PreferenciasJson.Contains(origemTexto)).ToListAsync(cancellationToken))
            TrocarJson(m, nameof(m.PreferenciasJson), origemTexto, destinoTexto, deduplicar: true);

        // Chaves Pix: as que o destino ainda não tem passam para ele (sem virar a padrão dele se ele já tiver uma).
        var chavesDestino = await db.PessoasChavesPix.Where(x => x.PessoaId == destinoId).ToListAsync(cancellationToken);
        var destinoTemPadrao = DestinoTemPadrao(chavesDestino);
        foreach (var chave in await db.PessoasChavesPix.Where(x => x.PessoaId == o).ToListAsync(cancellationToken))
        {
            if (chavesDestino.Any(x => x.Tipo == chave.Tipo && x.Chave == chave.Chave))
            {
                db.PessoasChavesPix.Remove(chave);
                continue;
            }

            Trocar(chave, nameof(chave.PessoaId), o, destinoId);
            if (destinoTemPadrao && chave.Padrao)
                db.Entry(chave).Property(nameof(chave.Padrao)).CurrentValue = false;
        }

        // Categorias padrão da pessoa: destino sem padrão herda o da origem.
        var origem = await db.Pessoas.IgnoreQueryFilters(FiltrosConsulta.SomenteLixeira).SingleOrDefaultAsync(x => x.Id == o, cancellationToken);
        var destino = await db.Pessoas.SingleOrDefaultAsync(x => x.Id == destinoId, cancellationToken);
        if (origem is not null && destino is not null)
        {
            if (destino.ContaGerencialDespesaId is null && origem.ContaGerencialDespesaId is not null)
                db.Entry(destino).Property(nameof(Pessoa.ContaGerencialDespesaId)).CurrentValue = origem.ContaGerencialDespesaId;
            if (destino.ContaGerencialReceitaId is null && origem.ContaGerencialReceitaId is not null)
                db.Entry(destino).Property(nameof(Pessoa.ContaGerencialReceitaId)).CurrentValue = origem.ContaGerencialReceitaId;
        }
    }

    public async Task<int> ContarReferenciasRestantesAsync(Guid pessoaId, CancellationToken cancellationToken)
    {
        var total = 0;
        foreach (var (entidade, campo, _) in ChavesEstrangeiras)
            total += await ContarFkAsync(entidade, campo, pessoaId, cancellationToken);
        foreach (var (entidade, campo, _) in ColunasJson)
            total += await ContarJsonAsync(entidade, campo, pessoaId.ToString(), cancellationToken);
        return total;
    }

    /// <summary>Ação gravada na trilha para a junção (o histórico mostra "Junção de cadastro duplicado").</summary>
    public const string AcaoAuditoria = Application.Auditoria.AuditoriaFormatador.AcaoJuncaoCadastroDuplicado;

    public void RegistrarAuditoriaJuncao(Pessoa origem, Pessoa destino, AnaliseMesclagemPessoa analise)
    {
        var dados = JsonSerializer.Serialize(new
        {
            Evento = "junção de cadastro duplicado",
            OrigemId = origem.Id,
            OrigemNome = origem.Nome,
            DestinoId = destino.Id,
            DestinoNome = destino.Nome,
            Resumo = analise.Contagem.Descrever(),
            Movidos = analise.Referencias.ToDictionary(r => $"{r.Tabela}.{r.Campo}", r => r.Quantidade),
            Descartados = analise.Conflitos.Where(c => !c.Bloqueia).Select(c => c.Descricao).ToList()
        });
        db.RegistrarEventoAuditoria(nameof(Pessoa), destino.Id, AcaoAuditoria, null, dados);
        db.RegistrarEventoAuditoria(nameof(Pessoa), origem.Id, AcaoAuditoria, null, dados);
    }

    public IDisposable PermitirReatribuicaoEmMesFechado() => db.PermitirReatribuicaoDePessoa();

    private void Trocar(object entidade, string propriedade, Guid origem, Guid destino)
    {
        var p = db.Entry(entidade).Property(propriedade);
        if (p.CurrentValue is Guid atual && atual == origem)
            p.CurrentValue = destino;
    }

    private void TrocarJson(object entidade, string propriedade, string origem, string destino, bool deduplicar)
    {
        var p = db.Entry(entidade).Property(propriedade);
        if (p.CurrentValue is string atual && atual.Contains(origem, StringComparison.OrdinalIgnoreCase))
            p.CurrentValue = TrocarNoJson(atual, origem, destino, deduplicar).Json;
    }

    /// <summary>
    /// Troca o id da origem pelo do destino em todo valor texto do JSON. Duplicou indica que alguma
    /// lista de textos passou a ter o destino duas vezes; com deduplicar, a repetição é removida.
    /// JSON inválido: troca no texto.
    /// </summary>
    public static (string Json, bool Duplicou) TrocarNoJson(string json, string origem, string destino, bool deduplicar)
    {
        JsonNode? raiz;
        try
        {
            raiz = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return (json.Replace(origem, destino, StringComparison.OrdinalIgnoreCase), false);
        }

        if (raiz is null)
            return (json, false);

        var duplicou = false;
        var nova = Visitar(raiz);
        return (nova.ToJsonString(), duplicou);

        JsonNode Visitar(JsonNode no)
        {
            switch (no)
            {
                case JsonObject obj:
                    foreach (var chave in obj.Select(p => p.Key).ToList())
                    {
                        if (obj[chave] is { } filho)
                            obj[chave] = Visitar(filho.DeepClone());
                    }

                    return obj;
                case JsonArray arr:
                    var itens = arr.Select(i => i is null ? null : Visitar(i.DeepClone())).ToList();
                    var textos = itens.Where(i => i is JsonValue v && v.TryGetValue<string>(out _))
                        .Select(i => i!.GetValue<string>().ToLowerInvariant()).ToList();
                    var temDuplicado = textos.Count != textos.Distinct().Count() &&
                                       textos.Count(t => t == destino.ToLowerInvariant()) > 1;
                    if (temDuplicado)
                    {
                        duplicou = true;
                        if (deduplicar)
                        {
                            var vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            itens = itens.Where(i => i is not JsonValue v || !v.TryGetValue<string>(out var t) || vistos.Add(t)).ToList();
                        }
                    }

                    return new JsonArray(itens.ToArray());
                case JsonValue valor when valor.TryGetValue<string>(out var texto) &&
                                          string.Equals(texto, origem, StringComparison.OrdinalIgnoreCase):
                    return JsonValue.Create(destino);
                default:
                    return no;
            }
        }
    }
}
