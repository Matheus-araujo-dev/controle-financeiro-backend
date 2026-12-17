---
grupo: consulta
resumo: Metas de orçamento × gasto real.
---
## Para que serve {#para_que_serve}

Mesma consulta da tela Orçamento (`GET /orcamentos`): metas por categoria e competência comparadas com o realizado. A categoria pai soma as filhas.

**Data usada:** o realizado do orçamento usa a data de **vencimento** (a mesma base do widget Receitas vs Despesas e da tela Orçamento), soma dos rateios, sem canceladas e sem a conta consolidada da fatura. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "estourei o orçamento de lazer?".

Não use para:
- Criar/alterar meta → `gerenciar_meta_orcamento`.

## Regras de negócio {#regras}

- `competencia` AAAA-MM (padrão: mês atual).
- `apenasComMeta` (padrão true): `false` lista todas as categorias de despesa, como a tela.

## Receitas {#receitas}

### Mês
```json
{ "competencia": "2026-12" }
```
