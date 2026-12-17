---
grupo: consulta
resumo: Os mesmos blocos das telas Dashboard e Relatórios, pelos mesmos serviços e filtros da tela.
---
## Para que serve {#para_que_serve}

Consulta os blocos do Dashboard e das abas de Relatórios pela `consulta` escolhida. Cada consulta chama o mesmo serviço do endpoint `/api/v1/dashboard/*` que a tela usa, com os mesmos filtros, e devolve a mesma resposta. É somente leitura: não grava nada e não pede confirmação.

| consulta | Tela | Endpoint |
|---|---|---|
| `resumo` | KPIs, vencidas, a vencer, lançamentos recentes | `/dashboard/resumo` |
| `fluxo_caixa` | Saúde do caixa, Cash Pulse, aba Fluxo de caixa | `/dashboard/fluxo-caixa` |
| `anomalias` | Alertas de cobranças | `/dashboard/anomalias` |
| `contas_gerenciais_resumo` | Despesas por categoria, aba Contas gerenciais | `/dashboard/contas-gerenciais/resumo` |
| `contas_gerenciais_serie` / `contas_gerenciais_lancamentos` | Detalhe de categoria | `/dashboard/contas-gerenciais/serie` e `/lancamentos` |
| `responsaveis_resumo` | Aba Responsáveis | `/dashboard/responsaveis/resumo` |
| `central_previsao_resumo` / `central_previsao_itens` | Aba Previsões | `/dashboard/central-previsao/resumo` e `/itens` |
| `comparativo_mensal` | Aba Comparativo mensal | `/dashboard/comparativo-mensal` |
| `resultado_mes` / `resultado_mes_composicao` | Widget Receitas vs Despesas e seu detalhamento | `/dashboard/resultado-mes` e `/composicao` |
| `dre` | Aba DRE doméstica | `/relatorios/dre` |
| `alertas_inteligentes` | Aba Alertas inteligentes | `/relatorios/alertas-inteligentes` |
| `inadimplencia` | Aba Inadimplência (aging por faixa de atraso) | `/relatorios/inadimplencia` |

## Regra do resultado do mês {#regra_resultado_mes}

`resultado_mes`, `comparativo_mensal`, `gerar_relatorio` e `comparar_meses` seguem a regra única do resultado do mês (manual: "Resultado do mês"): por vencimento, sem canceladas, item de cartão entra uma vez e a conta da fatura não, pagamento de fatura e transferência não são despesa/receita, reembolso é receita e a origem é despesa. A lista que compõe o total: `resultado_mes_composicao`.

`fluxo_caixa` NÃO é o resultado do mês: é o fluxo diário da tela (saldo realizado antes da janela + contas em aberto + movimentações + recorrências e compras importadas projetadas), igual ao gráfico.

## Qual data cada consulta usa {#datas}

- `resultado_mes`, `comparativo_mensal`: data de **vencimento**.
- `contas_gerenciais_*` (Despesas por categoria, aba Contas gerenciais) e `dre`: data de **vencimento**, mesma base de `resultado_mes` (sem canceladas, sem a conta da fatura), soma dos rateios por categoria; as categorias fecham com o widget Receitas vs Despesas e `contas_gerenciais_lancamentos` lista os lançamentos de cada total.
- `responsaveis_resumo`: data de **emissão** (competência), soma dos rateios.
- `fluxo_caixa`: vencimento na visão `Caixa` (padrão) ou emissão na visão `Economica`.
- `central_previsao_*` e `resumo`: vencimento.

## Quando usar e quando não usar {#quando_usar}

Use para: indicadores e gráficos do painel e dos relatórios; gastos por responsável (usa as cotas da conta única).

Não use para:
- Lista de contas → `buscar_contas_a_pagar`.
- Agenda/pendências com todos os itens → `buscar_agenda`.

## Regras de negócio {#regras}

- `consulta` obrigatória.
- `competencia` (AAAA-MM) é o filtro de mês da tela. Com competência a janela é o mês inteiro e `dias`/`dataInicial` são ignorados, como na API. Sem competência e sem `dataInicial`, usa o mês atual.
- `dataInicial` (AAAA-MM-DD) + `dias` (1 a 365): janela em dias, só sem competência. No `resumo`, `dias` são os dias projetados a partir de `dataInicial`/hoje.
- `contaBancariaIds` (lista de IDs): filtro "Contas" do dashboard, em `resumo` e `fluxo_caixa`.
- `visao`: `Caixa` (padrão) ou `Economica`, em `fluxo_caixa`.
- `tipo` (`Despesa`/`Receita`) e `responsavelId`: filtros da aba Contas gerenciais.
- `origem` e `status`: listas com um ou mais valores (aba Previsões). Valor desconhecido é recusado pelo backend, como na API. `data` filtra um dia em `central_previsao_itens`.
- `meses`: 2 a 12 no `comparativo_mensal` (fora disso devolve erro, igual à API; nunca é cortado em silêncio). `competencia` define o último mês do comparativo (padrão: mês atual).
- `alertas_inteligentes`: contas vencidas (todas, não só as 5 do card), saldo atual negativo, dias com risco no fluxo do mês, despesas mais de 20% acima / receitas mais de 20% abaixo do mês anterior (comparativo pela regra do resultado do mês) e comprometimento das recorrências a pagar ativas.
- `inadimplencia`: contas com status Vencida e vencimento até o fim do mês; dias de atraso contados até hoje; faixas Até 7, 8 a 15, 16 a 30 e Acima de 30 dias. Filtros `tipoInadimplencia` (`pagar`/`receber`), `busca`, `responsavelId` (pagador da conta a pagar, recebedor da conta a receber).

## Receitas {#receitas}

### Fluxo de caixa do mês só de uma conta
```json
{ "consulta": "fluxo_caixa", "competencia": "2026-12", "contaBancariaIds": ["<id da conta>"] }
```

### Previsões de recorrências e parcelas ainda previstas
```json
{ "consulta": "central_previsao_resumo", "competencia": "2026-12", "origem": ["Recorrencia", "Parcela"], "status": ["Previsto"] }
```

### Contas gerenciais de despesa de um responsável
```json
{ "consulta": "contas_gerenciais_resumo", "competencia": "2026-12", "tipo": "Despesa", "responsavelId": "<id>" }
```

### Aging da inadimplência a pagar
```json
{ "consulta": "inadimplencia", "competencia": "2026-12", "tipoInadimplencia": ["pagar"] }
```

### Comparativo de 3 meses terminando em outubro
```json
{ "consulta": "comparativo_mensal", "competencia": "2026-10", "meses": 3 }
```

### Resumo por responsável
```json
{ "consulta": "responsaveis_resumo", "competencia": "2026-12" }
```

### Lançamentos que compõem as despesas do mês
```json
{ "consulta": "resultado_mes_composicao", "competencia": "2026-12", "tipo": "Despesa" }
```
