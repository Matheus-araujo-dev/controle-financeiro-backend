---
grupo: conciliacao_importacao
resumo: Concilia, ignora, desfaz ou cria o lançamento de um item do extrato.
---
## Para que serve {#para_que_serve}

Vincula o item a uma movimentação, ignora, desfaz (volta o item conciliado ou ignorado para pendente e solta a movimentação; lançamentos criados continuam existindo), ou cria o lançamento (débito vira conta a pagar e crédito conta a receber, já liquidadas na conta do extrato).

Como na tela, `conciliar` exige `movimentacaoId` (não há conciliação sem vínculo): use a sugestão do item ou `listar_candidatos_conciliacao_bancaria`.

## Quando usar e quando não usar {#quando_usar}

Use para: resolver itens do extrato.

Não use para:
- Ver os itens → `buscar_conciliacoes_bancarias`.
- Achar a movimentação → `listar_candidatos_conciliacao_bancaria`.

## Receitas {#receitas}

### Conciliar
```json
{ "acao": "conciliar", "conciliacaoId": "<ID>", "itemId": "<ID>", "movimentacaoId": "<ID>" }
```

### Desfazer a conciliação
```json
{ "acao": "desfazer", "conciliacaoId": "<ID>", "itemId": "<ID>" }
```
