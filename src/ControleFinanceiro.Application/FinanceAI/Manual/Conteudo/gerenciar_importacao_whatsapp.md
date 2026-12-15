---
grupo: conciliacao_importacao
resumo: Reprocessa, confirma, reabre ou exclui uma importação do WhatsApp.
---
## Para que serve {#para_que_serve}

Ações sobre a importação inteira.

## Quando usar e quando não usar {#quando_usar}

Use para: aprovar o que chegou pelo WhatsApp.

Não use para:
- Um item só → `gerenciar_item_importacao_whatsapp`.

## Regras de negócio {#regras}

- Excluir é recusado se já gerou lançamentos.

## Receitas {#receitas}

### Confirmar importação
```json
{ "acao": "confirmar", "importacaoId": "<ID>" }
```
