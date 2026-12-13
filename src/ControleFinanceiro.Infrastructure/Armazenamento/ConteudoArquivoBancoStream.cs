namespace ControleFinanceiro.Infrastructure.Armazenamento;

/// <summary>
/// Stream somente leitura e posicionável sobre um arquivo guardado no banco: busca blocos de
/// tamanho fixo sob demanda, então o download (inclusive com Range) não carrega o arquivo inteiro.
/// </summary>
internal sealed class ConteudoArquivoBancoStream(ArquivosBanco arquivos, Guid id, long tamanho, int tamanhoBloco) : Stream
{
    private byte[] _bloco = [];
    private long _inicioBloco = -1;
    private long _posicao;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => tamanho;

    public override long Position
    {
        get => _posicao;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _posicao = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty || _posicao >= tamanho) return 0;
        if (!BlocoContemPosicao())
            Carregar(arquivos.LerBloco(id, _posicao, QuantidadeDoBloco()));
        return CopiarDoBloco(buffer);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty || _posicao >= tamanho) return 0;
        if (!BlocoContemPosicao())
            Carregar(await arquivos.LerBlocoAsync(id, _posicao, QuantidadeDoBloco(), cancellationToken));
        return CopiarDoBloco(buffer.Span);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _posicao + offset,
            SeekOrigin.End => tamanho + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        return _posicao;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private bool BlocoContemPosicao() =>
        _inicioBloco >= 0 && _posicao >= _inicioBloco && _posicao < _inicioBloco + _bloco.Length;

    private int QuantidadeDoBloco() => (int)Math.Min(tamanhoBloco, tamanho - _posicao);

    private void Carregar(byte[] bloco)
    {
        // Arquivo apagado no meio da leitura: melhor falhar do que entregar conteúdo truncado.
        if (bloco.Length == 0) throw new IOException("O arquivo foi removido durante a leitura.");
        _bloco = bloco;
        _inicioBloco = _posicao;
    }

    private int CopiarDoBloco(Span<byte> destino)
    {
        var deslocamento = (int)(_posicao - _inicioBloco);
        var quantidade = Math.Min(destino.Length, _bloco.Length - deslocamento);
        _bloco.AsSpan(deslocamento, quantidade).CopyTo(destino);
        _posicao += quantidade;
        return quantidade;
    }
}
