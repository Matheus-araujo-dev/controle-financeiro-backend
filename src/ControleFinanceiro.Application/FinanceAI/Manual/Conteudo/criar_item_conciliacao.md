---
grupo: cartao_fatura
resumo: Cria o lançamento de um item da fatura sem correspondência.
---
## Para que serve {#para_que_serve}

Cria a conta a pagar do item com as opções da tela de revisão: rateio, recorrência, reembolso, pagadores adicionais (com `modoDivisao`) e o que aprender.

## Quando usar e quando não usar {#quando_usar}

Use para: item da fatura que não existe no sistema.

Não use para:
- Item já lançado → `vincular_item_conciliacao`.

## Regras de negócio {#regras}

- `recebedorNome` que não existe vira **pessoa avulsa** (reaproveitada pelo nome); nunca cria cadastrada.
- Com `pagadoresAdicionaisNomes`, informe `modoDivisao`: `"unica"` (uma conta com cotas; aceita recorrência) para compra compartilhada; `"cada"` só se cada pessoa tem a própria cobrança.

## Receitas {#receitas}

### Criar dividido em conta única
```json
{ "faturaId": "<ID>", "conciliacaoId": "<ID>", "itemId": "<ID>", "descricao": "Mercado", "recebedorNome": "Carrefour", "pagadoresAdicionaisNomes": ["Ana"], "modoDivisao": "unica" }
```
