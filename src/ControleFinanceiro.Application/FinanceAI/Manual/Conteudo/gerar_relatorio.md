---
grupo: consulta
resumo: Dados consolidados do relatório mensal.
---
## Para que serve {#para_que_serve}

Despesas e receitas por categoria, despesas por responsável (cotas da conta única), vencidas e indicadores; formate a resposta. É somente leitura: não grava nada e não pede confirmação.

## Regra do resultado do mês {#regra_resultado_mes}

Receitas e despesas seguem a regra única do resultado do mês (manual: "Resultado do mês"): por vencimento, sem canceladas, item de cartão entra uma vez e a conta da fatura não, pagamento de fatura e transferência não são despesa/receita, reembolso é receita e a origem é despesa. Os totais batem com o widget Receitas vs Despesas, `gerar_relatorio`, `comparar_meses` e `buscar_dashboard` (`comparativo_mensal`, `fluxo_caixa`). A lista que compõe o total: `buscar_dashboard` com `consulta: "resultado_mes_composicao"`.

## Quando usar e quando não usar {#quando_usar}

Use para: relatório mensal completo.

Não use para:
- Arquivo PDF/Excel → `gerar_pdf` / `gerar_excel` com os dados.

## Receitas {#receitas}

### Mês
```json
{ "mes": 12, "ano": 2026 }
```
