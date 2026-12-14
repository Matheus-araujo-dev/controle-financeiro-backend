using ControleFinanceiro.SharedKernel.Common;

namespace ControleFinanceiro.Domain.Conciliacao;

public enum StatusImportacaoFatura
{
    /// <summary>Na fila ou em processamento (leitura, OCR, detecção, sugestões).</summary>
    Processando = 1,
    /// <summary>Revisão aberta: <see cref="ImportacaoFatura.ConciliacaoId"/> e <see cref="ImportacaoFatura.FaturaId"/> preenchidos.</summary>
    Concluida = 2,
    /// <summary>O cartão não pôde ser identificado; aguarda a escolha do usuário.</summary>
    AguardandoCartao = 3,
    /// <summary>PDF protegido: aguarda a senha (ou a senha correta).</summary>
    AguardandoSenha = 4,
    Falhou = 5
}

/// <summary>
/// Envio de um arquivo de fatura para importação (R2-IMP-04/05/14). É o estado durável do
/// processamento em segundo plano: o arquivo fica guardado (<see cref="ChaveArquivo"/>) e o registro
/// diz em que etapa está, para o trabalho ser retomado depois de um reinício do servidor.
/// </summary>
public sealed class ImportacaoFatura : TenantEntity
{
    public const int MaximoTentativas = 3;

    public static class Etapas
    {
        public const string Fila = "fila";
        public const string Leitura = "leitura";
        public const string Deteccao = "deteccao";
        public const string Sugestoes = "sugestoes";
        public const string Concluida = "concluida";
    }

    private ImportacaoFatura() { }

    public string NomeArquivo { get; private set; } = string.Empty;
    public FormatoArquivo Formato { get; private set; }
    public string? ChaveArquivo { get; private set; }
    public string HashArquivo { get; private set; } = string.Empty;
    public long TamanhoBytes { get; private set; }
    public Guid? CartaoIdInformado { get; private set; }
    public Guid? FaturaIdInformada { get; private set; }
    public StatusImportacaoFatura Status { get; private set; }
    public string Etapa { get; private set; } = Etapas.Fila;
    public int Tentativas { get; private set; }
    public DateTime? ProcessandoDesdeUtc { get; private set; }
    public string? ErroCodigo { get; private set; }
    public string? ErroMensagem { get; private set; }
    /// <summary>Resultado da detecção (cartão, vencimento, ambiguidade, avisos) em JSON.</summary>
    public string? ResultadoJson { get; private set; }
    public Guid? FaturaId { get; private set; }
    public Guid? ConciliacaoId { get; private set; }

    public static ImportacaoFatura Criar(string nomeArquivo, FormatoArquivo formato, string hashArquivo, long tamanhoBytes,
        Guid? cartaoId, Guid? faturaId)
    {
        if (string.IsNullOrWhiteSpace(nomeArquivo) || string.IsNullOrWhiteSpace(hashArquivo) || tamanhoBytes <= 0)
            throw new ArgumentException("Arquivo da fatura é obrigatório.");
        var nome = nomeArquivo.Trim();
        return new ImportacaoFatura
        {
            NomeArquivo = nome.Length > 255 ? nome[^255..] : nome,
            Formato = formato,
            HashArquivo = hashArquivo,
            TamanhoBytes = tamanhoBytes,
            CartaoIdInformado = cartaoId == Guid.Empty ? null : cartaoId,
            FaturaIdInformada = faturaId == Guid.Empty ? null : faturaId,
            Status = StatusImportacaoFatura.Processando
        };
    }

    public void DefinirArquivo(string chaveArquivo)
    {
        if (string.IsNullOrWhiteSpace(chaveArquivo)) throw new ArgumentException("Chave do arquivo é obrigatória.");
        ChaveArquivo = chaveArquivo;
    }

    /// <summary>Está na fila, ou o processamento anterior foi interrompido (servidor reiniciado).</summary>
    public bool PodeSerAssumida(DateTime agoraUtc, TimeSpan validadeDoProcessamento) =>
        Status == StatusImportacaoFatura.Processando
        && (!ProcessandoDesdeUtc.HasValue || ProcessandoDesdeUtc.Value < agoraUtc - validadeDoProcessamento);

    public void IniciarProcessamento(DateTime agoraUtc)
    {
        if (Status != StatusImportacaoFatura.Processando) throw new InvalidOperationException("A importação não está aguardando processamento.");
        Tentativas++;
        ProcessandoDesdeUtc = agoraUtc;
        Etapa = Etapas.Leitura;
    }

    /// <summary>Falha inesperada: volta para a fila para uma nova tentativa.</summary>
    public void LiberarParaNovaTentativa()
    {
        if (Status != StatusImportacaoFatura.Processando) return;
        ProcessandoDesdeUtc = null;
        Etapa = Etapas.Fila;
    }

    public void DefinirEtapa(string etapa)
    {
        if (Status == StatusImportacaoFatura.Processando) Etapa = etapa;
    }

    public void Concluir(Guid faturaId, Guid conciliacaoId, string resultadoJson)
    {
        if (faturaId == Guid.Empty || conciliacaoId == Guid.Empty) throw new ArgumentException("Fatura e revisão são obrigatórias.");
        Status = StatusImportacaoFatura.Concluida;
        Etapa = Etapas.Concluida;
        FaturaId = faturaId;
        ConciliacaoId = conciliacaoId;
        ResultadoJson = resultadoJson;
        Encerrar(liberarArquivo: true);
    }

    public void AguardarCartao(string resultadoJson)
    {
        Status = StatusImportacaoFatura.AguardandoCartao;
        ResultadoJson = resultadoJson;
        Encerrar(liberarArquivo: false);
    }

    public void AguardarSenha(string codigo, string mensagem)
    {
        Status = StatusImportacaoFatura.AguardandoSenha;
        Encerrar(liberarArquivo: false);
        DefinirErro(codigo, mensagem);
    }

    public void Falhar(string codigo, string mensagem)
    {
        Status = StatusImportacaoFatura.Falhou;
        Encerrar(liberarArquivo: true);
        DefinirErro(codigo, mensagem);
    }

    public const string CodigoCancelada = "IMPORTACAO_CANCELADA";

    public bool Cancelada => Status == StatusImportacaoFatura.Falhou && ErroCodigo == CodigoCancelada;

    /// <summary>
    /// O usuário desistiu de um envio que ainda não terminou (na fila, processando ou aguardando
    /// cartão/senha). Fica como falha com o código de cancelamento; o arquivo guardado é liberado.
    /// </summary>
    public void Cancelar()
    {
        if (Cancelada) return;
        if (Status is StatusImportacaoFatura.Concluida or StatusImportacaoFatura.Falhou)
            throw new InvalidOperationException("Esta importação já terminou e não pode ser cancelada.");
        Falhar(CodigoCancelada, "Importação cancelada.");
    }

    /// <summary>Volta para a fila com o cartão escolhido (ambiguidade) ou depois de a senha ser informada.</summary>
    public void Retomar(Guid? cartaoId)
    {
        if (Status is not (StatusImportacaoFatura.AguardandoCartao or StatusImportacaoFatura.AguardandoSenha))
            throw new InvalidOperationException("Esta importação não está aguardando cartão nem senha.");
        if (ChaveArquivo is null) throw new InvalidOperationException("O arquivo desta importação não está mais disponível. Envie-o de novo.");
        if (cartaoId.HasValue && cartaoId != Guid.Empty) CartaoIdInformado = cartaoId;
        Status = StatusImportacaoFatura.Processando;
        Etapa = Etapas.Fila;
        Tentativas = 0;
        ProcessandoDesdeUtc = null;
        ErroCodigo = null;
        ErroMensagem = null;
        ResultadoJson = null;
    }

    /// <summary>Chave do arquivo a apagar do armazenamento depois de um estado final.</summary>
    public string? ArquivoParaRemover { get; private set; }

    private void Encerrar(bool liberarArquivo)
    {
        ProcessandoDesdeUtc = null;
        ErroCodigo = null;
        ErroMensagem = null;
        if (!liberarArquivo) return;
        ArquivoParaRemover = ChaveArquivo;
        ChaveArquivo = null;
    }

    private void DefinirErro(string codigo, string mensagem)
    {
        ErroCodigo = codigo.Length > 60 ? codigo[..60] : codigo;
        ErroMensagem = mensagem.Length > 1000 ? mensagem[..1000] : mensagem;
    }
}
