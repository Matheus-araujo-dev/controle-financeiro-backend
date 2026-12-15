---
grupo: consulta
resumo: Extrato: movimentações financeiras com filtros e paginação.
---
## Para que serve {#para_que_serve}

Movimentações (entradas/saídas efetivas) por período, conta, tipo e busca. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "extrato do Itaú", "o que saiu da conta".

Não use para:
- Contas em aberto → `buscar_contas_a_pagar`.

## Receitas {#receitas}

### Do mês
```json
{ "mes": 12, "ano": 2026 }
```
