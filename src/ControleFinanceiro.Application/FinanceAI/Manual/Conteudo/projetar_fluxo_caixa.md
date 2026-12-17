---
grupo: consulta
resumo: Projeção diária de saldo para os próximos dias.
---
## Para que serve {#para_que_serve}

Projeta o saldo diário de hoje até hoje + `dias` com a MESMA implementação do fluxo de caixa do dashboard (`/dashboard/fluxo-caixa?dataInicial=hoje&dias=N`, visão Caixa): saldo realizado até ontem, contas em aberto pelo vencimento dentro da janela (descontado o já pago das parciais), movimentações, recorrências e compras importadas. Contas vencidas antes de hoje ficam fora da janela, como no gráfico da tela (veja-as em `buscar_agenda` modo `pendencias`). Aponta dias de risco. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "vai faltar dinheiro?".

Não use para:
- Saldo de hoje → `buscar_saldo_atual`.

## Regras de negócio {#regras}

- `dias` de 1 a 90 (padrão 30).
- `contaBancariaIds`: filtro de contas, como no dashboard.

## Receitas {#receitas}

### 30 dias
```json
{ "dias": 30 }
```
