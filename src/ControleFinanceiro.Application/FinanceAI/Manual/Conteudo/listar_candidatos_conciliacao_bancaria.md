---
grupo: consulta
resumo: Lista as movimentações que podem ser vinculadas a um item do extrato.
---
## Para que serve {#para_que_serve}

A mesma lista do botão **Escolher movimentação** da tela de conciliação (`GET /conciliacoes/{id}/itens/{itemId}/candidatos`): movimentações da conta do extrato, do mesmo sentido do item (débito = saída, crédito = entrada), com data até 3 dias antes ou depois do item (a mesma janela da sugestão automática), não canceladas e não vinculadas a outro item. Ordenadas pela proximidade de valor e de data. É somente leitura.

## Quando usar e quando não usar {#quando_usar}

Use para: escolher a movimentação de um item sem sugestão (ou com sugestão errada).

Não use para:
- Conciliar → `gerenciar_item_conciliacao_bancaria` (acao=conciliar, movimentacaoId).
- Item sem movimentação correspondente → `gerenciar_item_conciliacao_bancaria` (acao=criar_lancamento ou ignorar).

## Receitas {#receitas}

### Candidatos de um item
```json
{ "conciliacaoId": "<ID>", "itemId": "<ID>" }
```
