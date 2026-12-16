---
grupo: consulta
resumo: Dados do dashboard: anomalias, resumo, fluxo de caixa, categorias, responsáveis, previsão, comparativo.
---
## Para que serve {#para_que_serve}

Consulta os blocos do dashboard pela `consulta` escolhida. É somente leitura: não grava nada e não pede confirmação.

## Regra do resultado do mês {#regra_resultado_mes}

Receitas e despesas seguem a regra única do resultado do mês (manual: "Resultado do mês"): por vencimento, sem canceladas, item de cartão entra uma vez e a conta da fatura não, pagamento de fatura e transferência não são despesa/receita, reembolso é receita e a origem é despesa. Os totais batem com o widget Receitas vs Despesas, `gerar_relatorio`, `comparar_meses` e `buscar_dashboard` (`comparativo_mensal`, `fluxo_caixa`). A lista que compõe o total: `buscar_dashboard` com `consulta: "resultado_mes_composicao"`.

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

### Lançamentos que compõem as despesas do mês
```json
{ "consulta": "resultado_mes_composicao", "competencia": "2026-12", "tipo": "Despesa" }
```
