using System.Text.Json.Nodes;
using ControleFinanceiro.Application.Anexos;
using ControleFinanceiro.Application.Common.Exceptions;
using ControleFinanceiro.Application.FinanceAI.Agente;

namespace ControleFinanceiro.Application.FinanceAI.Tools;

/// <summary>
/// Anexar/baixar/excluir anexo pelo agente/MCP, pelo mesmo AnexoAppService da tela
/// (tipos PDF/JPG/PNG/WEBP/TXT com assinatura conferida, até 10 MB, entidades
/// contas-pagar/contas-receber/faturas/compras-planejadas). Listar continua em
/// buscar_anexos. Baixar devolve o arquivo como arquivo gerado (resource_link no MCP,
/// download no chat) — base64 no texto não cabe no teto de saída da ferramenta.
/// No MCP o upload vai em arquivoBase64 (~700 KB pelo corpo de 1 MiB); no chat pode
/// usar o arquivo anexado à conversa. Arquivo maior: pela tela.
/// </summary>
public sealed class GerenciarAnexosTool(AnexoAppService anexos) : IFinanceTool
{
    private static readonly IReadOnlyDictionary<string, string> MimePorExtensao =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".pdf"] = "application/pdf",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".png"] = "image/png",
            [".webp"] = "image/webp",
            [".txt"] = "text/plain"
        };

    public string Name => "gerenciar_anexos";
    public string Description => "Anexa, baixa ou exclui um anexo de conta a pagar/receber, fatura ou compra planejada, com os mesmos limites da tela (PDF, JPG, PNG, WEBP ou TXT, até 10 MB). Para listar use buscar_anexos. Anexar: arquivoBase64 + nomeArquivo (no MCP até ~700 KB) ou o arquivo anexado ao chat. Baixar: devolve o arquivo para download (resource_link no MCP).";
    public string InputSchema => """
        {
          "type": "object",
          "properties": {
            "acao": { "type": "string", "enum": ["anexar", "baixar", "excluir"], "description": "Ação a executar" },
            "tipoEntidade": { "type": "string", "enum": ["contas-pagar", "contas-receber", "faturas", "compras-planejadas"], "description": "Tipo da entidade (anexar/excluir)" },
            "entidadeId": { "type": "string", "description": "ID da entidade (GUID) (anexar/excluir)" },
            "anexoId": { "type": "string", "description": "ID do anexo (GUID) (baixar/excluir; vem de buscar_anexos)" },
        """ + ArquivoBase64Agente.SchemaArquivo + """
          },
          "required": ["acao"]
        }
        """;

    public async Task<string> ExecuteAsync(string inputJson, ToolContext context, CancellationToken cancellationToken)
    {
        var input = JsonNode.Parse(inputJson);
        var acao = input?["acao"]?.GetValue<string>()?.Trim().ToLowerInvariant();
        try
        {
            return acao switch
            {
                "anexar" => await AnexarAsync(input!, context, cancellationToken),
                "baixar" => await BaixarAsync(input!, context, cancellationToken),
                "excluir" => await ExcluirAsync(input!, cancellationToken),
                _ => AgenteJson.Serializar(new { erro = "Ação inválida. Use: anexar, baixar ou excluir." })
            };
        }
        catch (ApplicationValidationException ex)
        {
            return ErroFerramenta.Criar(CodigoErroFerramenta.Validacao,
                string.Join(" ", ex.Errors.SelectMany(e => e.Value)));
        }
    }

    private async Task<string> AnexarAsync(JsonNode input, ToolContext context, CancellationToken ct)
    {
        var tipoEntidade = input["tipoEntidade"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(tipoEntidade) || !Guid.TryParse(input["entidadeId"]?.GetValue<string>(), out var entidadeId))
            return AgenteJson.Serializar(new { erro = "anexar exige tipoEntidade e entidadeId (GUID)." });

        var (arquivoBase64, erroArquivo) = ArquivoBase64Agente.Ler(input, "anexo.pdf");
        if (erroArquivo is not null)
            return AgenteJson.Serializar(new { erro = erroArquivo });
        using var temporario = arquivoBase64;

        var caminho = temporario?.Caminho ?? context.ArquivoAnexoPath;
        var nome = temporario?.Nome ?? context.ArquivoAnexoNome;
        if (string.IsNullOrWhiteSpace(caminho) || string.IsNullOrWhiteSpace(nome) || !File.Exists(caminho))
            return AgenteJson.Serializar(new
            {
                erro = "Nenhum arquivo informado. Envie arquivoBase64 + nomeArquivo ou anexe o arquivo à conversa."
            });

        var extensao = Path.GetExtension(nome);
        if (!MimePorExtensao.TryGetValue(extensao, out var mime))
            return AgenteJson.Serializar(new
            {
                erro = "Tipo de arquivo nao permitido. Use PDF, JPG, PNG, WEBP ou TXT."
            });

        await using var stream = new FileStream(caminho, FileMode.Open, FileAccess.Read);
        var anexo = await anexos.AdicionarAsync(tipoEntidade, entidadeId, nome, mime, stream.Length, stream, ct);
        if (anexo is null)
            return RespostaFerramenta.NaoEncontrado("entidadeId", "Entidade não encontrada nesta família.");

        return AgenteJson.Serializar(new
        {
            sucesso = true,
            mensagem = $"Anexo '{anexo.NomeArquivo}' adicionado.",
            anexo = new
            {
                id = anexo.Id,
                nomeArquivo = anexo.NomeArquivo,
                mimeType = anexo.MimeType,
                tamanhoBytes = anexo.TamanhoBytes,
                urlConteudo = anexo.UrlConteudo
            }
        });
    }

    private async Task<string> BaixarAsync(JsonNode input, ToolContext context, CancellationToken ct)
    {
        if (!Guid.TryParse(input["anexoId"]?.GetValue<string>(), out var anexoId))
            return AgenteJson.Serializar(new { erro = "baixar exige anexoId (GUID)." });

        var conteudo = await anexos.ObterConteudoAsync(anexoId, ct);
        if (conteudo is null)
            return RespostaFerramenta.NaoEncontrado("anexoId", "Anexo não encontrado nesta família.");
        if (conteudo.Conteudo is null)
            return AgenteJson.Serializar(new { erro = AnexoConteudoResult.MensagemArquivoIndisponivel });
        if (context.FileService is null)
            return AgenteJson.Serializar(new { erro = "Serviço de arquivos não disponível para baixar o anexo." });

        byte[] bytes;
        await using (var stream = conteudo.Conteudo)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct);
            bytes = buffer.ToArray();
        }
        var arquivo = await context.FileService.SalvarAsync(
            context.FamiliaId, conteudo.NomeArquivo, conteudo.MimeType, bytes, ct);
        context.ArquivosGerados.Add(arquivo);

        return AgenteJson.Serializar(new
        {
            sucesso = true,
            mensagem = $"Anexo '{conteudo.NomeArquivo}' pronto para download.",
            arquivo = new { arquivo.Nome, arquivo.MimeType, arquivo.Url, arquivo.TamanhoBytes },
            urlConteudoOriginal = $"/api/v1/anexos/{anexoId}/conteudo"
        });
    }

    private async Task<string> ExcluirAsync(JsonNode input, CancellationToken ct)
    {
        var tipoEntidade = input["tipoEntidade"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(tipoEntidade)
            || !Guid.TryParse(input["entidadeId"]?.GetValue<string>(), out var entidadeId)
            || !Guid.TryParse(input["anexoId"]?.GetValue<string>(), out var anexoId))
            return AgenteJson.Serializar(new { erro = "excluir exige tipoEntidade, entidadeId e anexoId (GUIDs)." });

        var excluido = await anexos.ExcluirAsync(tipoEntidade, entidadeId, anexoId, ct);
        return excluido
            ? AgenteJson.Serializar(new { sucesso = true, mensagem = "Anexo excluído.", anexoId })
            : RespostaFerramenta.NaoEncontrado("anexoId", "Anexo não encontrado nesta entidade.");
    }
}
