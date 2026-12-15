---
grupo: conciliacao_importacao
resumo: Inicia conciliação bancária a partir de OFX/CSV.
---
## Para que serve {#para_que_serve}

Faz o parse do extrato (anexo do chat ou `arquivoBase64`) e encontra correspondências com lançamentos.

## Quando usar e quando não usar {#quando_usar}

Use para: conferir o extrato do banco.

Não use para:
- Conciliação de fatura de cartão → `iniciar_conciliacao_fatura`.

## Receitas {#receitas}

### Com arquivo
```json
{ "contaBancariaNome": "Itaú", "arquivoBase64": "<base64>", "nomeArquivo": "extrato.ofx" }
```
