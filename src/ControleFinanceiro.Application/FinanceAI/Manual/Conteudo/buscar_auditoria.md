---
grupo: consulta
resumo: Auditoria geral da família com filtros (somente administrador).
---
## Para que serve {#para_que_serve}

Lista as alterações de todos os registros da família, mais recentes primeiro, com filtros de período, autor, origem, tipo e ação, paginada. Restrita ao administrador. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "o que mudou esta semana", "o que foi feito pelo MCP", "quem excluiu algo".

Não use para:
- Histórico de um registro específico → `buscar_historico`.

## Receitas {#receitas}

### Alterações feitas pelo MCP em dezembro
```json
{ "dataInicio": "2026-12-01", "dataFim": "2026-12-31", "origem": "Mcp" }
```
