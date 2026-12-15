---
grupo: planejamento
resumo: Cria, atualiza ou exclui metas de orçamento (só administrador).
---
## Para que serve {#para_que_serve}

Meta de gasto por categoria e competência (criar numa que já existe atualiza o valor).

## Quando usar e quando não usar {#quando_usar}

Use para: limitar gastos por categoria.

Não use para:
- Comparar com o real → `buscar_metas_orcamento`.

## Receitas {#receitas}

### Criar
```json
{ "acao": "criar", "contaGerencialId": "Lazer", "competencia": "2026-12", "valorMeta": 400 }
```
