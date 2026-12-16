---
grupo: cartao_fatura
resumo: Inicia a revisão (conciliação) de uma fatura a partir do arquivo.
---
## Para que serve {#para_que_serve}

Lê o arquivo da fatura (PDF, CSV, OFX — anexo do chat ou `arquivoBase64`), detecta cartão/fatura e encontra correspondências com lançamentos existentes.

## Quando usar e quando não usar {#quando_usar}

Use para: conferir uma fatura contra o que já foi lançado.

Não use para:
- Importação simples sem conferir → `importar_fatura_cartao`.

## Regras de negócio {#regras}

- Informe `cartaoNome`/`faturaId` só se a detecção pedir.

## Receitas {#receitas}

### Com arquivo
```json
{ "arquivoBase64": "<base64>", "nomeArquivo": "fatura.pdf" }
```

## Sequência de chamadas {#sequencia}

`iniciar_conciliacao_fatura` → `listar_itens_pendentes_conciliacao` → por item: `vincular_item_conciliacao`, `criar_item_conciliacao` ou `ignorar_item_conciliacao`; ou vários de uma vez com `processar_revisao_fatura` (mesma operação do botão Confirmar da tela). Reembolso de item: confira antes com `previa_reembolso_item_fatura`.
