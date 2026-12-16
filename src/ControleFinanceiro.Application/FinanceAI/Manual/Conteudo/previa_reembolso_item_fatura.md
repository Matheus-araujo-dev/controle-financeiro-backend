---
grupo: cartao_fatura
resumo: Prévia (sem gravar) do reembolso de um item da revisão de fatura, igual à tela.
---
## Para que serve {#para_que_serve}

Mostra como fica o reembolso de um item da revisão de fatura antes de vincular ou criar com reembolso: uma linha por pagador e parcela, com valor e vencimento. Usa o mesmo cálculo da tela e da API (`POST .../conciliacoes/{id}/itens/{itemId}/previa-reembolso`). Somente leitura.

## Quando usar e quando não usar {#quando_usar}

Use para: o usuário quer gerar reembolso de um item e precisa ver a divisão antes de confirmar.

Não use para:
- Gravar o reembolso → `vincular_item_conciliacao`, `criar_item_conciliacao` ou `processar_revisao_fatura` com `reembolso`.

## Regras de negócio {#regras}

- Só item pendente e com valor positivo (estorno não gera reembolso).
- `valorTotal` padrão = valor do item; `dataVencimento` padrão = vencimento da fatura.
- O valor é dividido igualmente entre os pagadores e, com `parcelarIgual`, entre as parcelas da compra (vencimentos da compra; sem `contaPagarId`, o da fatura).

## Receitas {#receitas}

### Dois pagadores
```json
{ "faturaId": "<ID>", "conciliacaoId": "<ID>", "itemId": "<ID>", "pagadoresNomes": ["Ana", "Bruno"] }
```
