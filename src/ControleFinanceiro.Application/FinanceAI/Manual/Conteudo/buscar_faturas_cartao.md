---
grupo: consulta
resumo: Lista faturas de cartão (competência, vencimento, valor, status) e, opcionalmente, as compras.
---
## Para que serve {#para_que_serve}

Faturas com cartão, competência, vencimento, valor e status (aberta, fechada, paga). É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "quanto devo no cartão", achar a competência antes de pagar.

Não use para:
- Pagar/fechar → `gerenciar_fatura`.

## Regras de negócio {#regras}

- `incluirLancamentos: true` traz as compras.

## Receitas {#receitas}

### Do mês com compras
```json
{ "mes": 12, "ano": 2026, "incluirLancamentos": true }
```
