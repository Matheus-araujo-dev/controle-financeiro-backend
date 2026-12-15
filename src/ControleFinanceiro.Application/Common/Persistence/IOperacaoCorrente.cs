namespace ControleFinanceiro.Application.Common.Persistence;

/// <summary>
/// Operação de escrita em curso (uma requisição da tela, um lote ou uma chamada de ferramenta).
/// Tudo o que for gravado enquanto ela está aberta é registrado para poder ser desfeito
/// (<see cref="IDesfazerOperacao"/>); a resposta devolve <see cref="Id"/> como "operacaoId".
/// </summary>
public interface IOperacaoCorrente
{
    /// <summary>Id da operação aberta, ou null quando nenhuma escrita está sendo registrada.</summary>
    Guid? Id { get; }

    /// <summary>True quando alguma gravação foi registrada na operação aberta.</summary>
    bool Registrou { get; }

    /// <summary>Abre uma operação nova (encerra a anterior).</summary>
    Guid Iniciar();

    void Encerrar();

    /// <summary>Marcado pelo contexto ao gravar algo dentro da operação.</summary>
    void MarcarRegistro();

    /// <summary>Executa sem registrar (ex.: o próprio desfazer).</summary>
    IDisposable Suspender();
}

public sealed class OperacaoCorrente : IOperacaoCorrente
{
    private Guid? _id;
    private int _suspensoes;

    public Guid? Id => _suspensoes > 0 ? null : _id;

    public bool Registrou { get; private set; }

    public Guid Iniciar()
    {
        _id = Guid.NewGuid();
        Registrou = false;
        return _id.Value;
    }

    public void Encerrar()
    {
        _id = null;
        Registrou = false;
    }

    public void MarcarRegistro()
    {
        if (_id.HasValue && _suspensoes == 0)
        {
            Registrou = true;
        }
    }

    public IDisposable Suspender()
    {
        _suspensoes++;
        return new Retomada(this);
    }

    private sealed class Retomada(OperacaoCorrente operacao) : IDisposable
    {
        private bool _feito;

        public void Dispose()
        {
            if (_feito) return;
            _feito = true;
            operacao._suspensoes--;
        }
    }
}

/// <summary>Resultado de desfazer uma operação.</summary>
public sealed record ResultadoDesfazer(Guid OperacaoId, int Revertidos, string Mensagem);

/// <summary>
/// Desfaz uma operação recente inteira (criações viram exclusão definitiva, alterações voltam aos
/// valores anteriores, exclusões voltam da lixeira). Recusa se algo mudou depois ou se o prazo passou.
/// </summary>
public interface IDesfazerOperacao
{
    /// <summary>Prazo aceito no servidor (a tela oferece 10 s; a tolerância cobre latência).</summary>
    public static readonly TimeSpan Prazo = TimeSpan.FromSeconds(60);

    Task<ResultadoDesfazer> DesfazerAsync(Guid operacaoId, CancellationToken cancellationToken);

    /// <summary>Remove os registros de desfazer antigos (expurgo periódico).</summary>
    Task<int> RemoverAnterioresAsync(DateTime limiteUtc, CancellationToken cancellationToken);
}

/// <summary>
/// Ponto de salvamento dentro da transação corrente: um item do lote que falha volta só ele,
/// sem abortar a transação inteira (no PostgreSQL, um erro invalida a transação sem savepoint).
/// </summary>
public interface IPontoDeSalvamento
{
    /// <summary>
    /// Executa <paramref name="operacao"/> num savepoint; se ela lançar, ou se
    /// <paramref name="manter"/> devolver false, desfaz só o que ela fez.
    /// </summary>
    Task<T> ExecutarAsync<T>(Func<Task<T>> operacao, Func<T, bool> manter, CancellationToken cancellationToken);
}
