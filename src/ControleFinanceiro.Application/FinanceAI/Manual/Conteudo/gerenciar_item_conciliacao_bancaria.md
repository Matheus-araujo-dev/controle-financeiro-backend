---
grupo: conciliacao_importacao
resumo: Concilia, ignora ou cria o lançamento de um item do extrato.
---
## Para que serve {#para_que_serve}

Vincula o item a uma movimentação, ignora, ou cria o lançamento (débito vira conta a pagar e crédito conta a receber, já liquidadas na conta do extrato).

## Quando usar e quando não usar {#quando_usar}

Use para: resolver itens do extrato.

Não use para:
- Ver os itens → `buscar_conciliacoes_bancarias`.

## Receitas {#receitas}

### Conciliar
```json
{ "acao": "conciliar", "conciliacaoId": "<ID>", "itemId": "<ID>", "movimentacaoId": "<ID>" }
```
