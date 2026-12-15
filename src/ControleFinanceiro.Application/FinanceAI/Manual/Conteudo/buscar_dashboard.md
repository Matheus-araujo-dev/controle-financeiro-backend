---
grupo: consulta
resumo: Dados do dashboard: anomalias, resumo, fluxo de caixa, categorias, responsáveis, previsão, comparativo.
---
## Para que serve {#para_que_serve}

Consulta os blocos do dashboard pela `consulta` escolhida. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: indicadores e gráficos do painel; gastos por responsável (usa as cotas da conta única).

Não use para:
- Lista de contas → `buscar_contas_a_pagar`.

## Regras de negócio {#regras}

- `consulta` obrigatória; `competencia` (AAAA-MM), `dias`, `tipo`, `contaGerencialId`, `meses` conforme a consulta.

## Receitas {#receitas}

### Resumo por responsável
```json
{ "consulta": "responsaveis_resumo", "competencia": "2026-12" }
```
