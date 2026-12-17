---
grupo: arquivos_anexos
resumo: Lê códigos de pagamento (boleto, Pix copia-e-cola) de um PDF ou de textos de QR Code.
---
## Para que serve {#para_que_serve}

O mesmo leitor do botão **Ler de PDF/imagem** do campo de código de pagamento da tela (`POST /codigos-pagamento/extrair`): procura linhas digitáveis de boleto/convênio e Pix copia-e-cola no texto de um PDF (até 10 MB, 30 páginas) e analisa textos já lidos do arquivo (ex.: conteúdo de um QR Code, até 20). Devolve os candidatos com tipo, valor, vencimento, recebedor e página. É somente leitura.

## Quando usar e quando não usar {#quando_usar}

Use para: pegar o código de um boleto ou cobrança Pix enviado em PDF.

Não use para:
- Gravar o código → envie `codigoPagamento` em `criar_lancamento`/`alterar_lancamento`.
- Imagem: a tela decodifica o QR no navegador; pelo MCP, leia o QR e envie o conteúdo em `textos`.

## Receitas {#receitas}

### PDF anexado
```json
{}
```

### PDF em base64
```json
{ "arquivoBase64": "<base64>", "nomeArquivo": "boleto.pdf" }
```

### Conteúdo de QR Code
```json
{ "textos": ["00020126580014br.gov.bcb.pix..."] }
```
