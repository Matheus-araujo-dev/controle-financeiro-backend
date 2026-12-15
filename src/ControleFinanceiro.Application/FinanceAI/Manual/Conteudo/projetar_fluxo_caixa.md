---
grupo: consulta
resumo: Projeção diária de saldo para os próximos dias.
---
## Para que serve {#para_que_serve}

Projeta o saldo diário com contas em aberto (inclusive atrasadas, parciais, futuras e compras em fatura) e o saldo atual; aponta dias de risco. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "vai faltar dinheiro?".

Não use para:
- Saldo de hoje → `buscar_saldo_atual`.

## Receitas {#receitas}

### 30 dias
```json
{ "dias": 30 }
```
