---
grupo: consulta
resumo: Gastos de um membro num período (conta única conta a cota).
---
## Para que serve {#para_que_serve}

Gastos de um membro; na conta única dividida, cada participante entra com a sua cota. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "quanto a Ana gastou".

Não use para:
- Por categoria → `buscar_gastos_por_categoria`.

## Regras de negócio {#regras}

- Membro (papel) só consulta o próprio `membroId`; administrador consulta qualquer um.

## Receitas {#receitas}

### Mês de um membro
```json
{ "mes": 12, "ano": 2026, "membroId": "Ana" }
```
