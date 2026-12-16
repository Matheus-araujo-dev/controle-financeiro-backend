---
grupo: consulta
resumo: Compara dois meses lado a lado.
---
## Para que serve {#para_que_serve}

Despesas, receitas, saldo e maiores categorias de dois meses. É somente leitura: não grava nada e não pede confirmação.

## Regra do resultado do mês {#regra_resultado_mes}

Receitas e despesas seguem a regra única do resultado do mês (manual: "Resultado do mês"): por vencimento, sem canceladas, item de cartão entra uma vez e a conta da fatura não, pagamento de fatura e transferência não são despesa/receita, reembolso é receita e a origem é despesa. Os totais batem com o widget Receitas vs Despesas, `gerar_relatorio`, `comparar_meses` e `buscar_dashboard` (`comparativo_mensal`, `fluxo_caixa`). A lista que compõe o total: `buscar_dashboard` com `consulta: "resultado_mes_composicao"`.

## Quando usar e quando não usar {#quando_usar}

Use para: "gastei mais que no mês passado?".

Não use para:
- Série longa → `buscar_dashboard` comparativo_mensal.

## Receitas {#receitas}

### Nov × Dez
```json
{ "mes1": 11, "ano1": 2026, "mes2": 12, "ano2": 2026 }
```
