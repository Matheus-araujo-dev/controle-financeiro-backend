---
grupo: planejamento
resumo: Fecha ou reabre um mês (só administrador).
---
## Para que serve {#para_que_serve}

Fecha o mês (sem bloqueios) ou reabre com justificativa.

## Quando usar e quando não usar {#quando_usar}

Use para: fechar o mês contábil.

Não use para:
- Consultar → `buscar_fechamentos_mensais`.

## Regras de negócio {#regras}

- Reabrir exige `justificativa`.

## Receitas {#receitas}

### Fechar
```json
{ "acao": "fechar", "competencia": "2026-11" }
```
