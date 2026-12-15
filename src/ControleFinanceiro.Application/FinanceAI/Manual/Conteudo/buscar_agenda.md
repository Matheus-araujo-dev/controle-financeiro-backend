---
grupo: consulta
resumo: Agenda de vencimentos, pendências e configuração de alertas.
---
## Para que serve {#para_que_serve}

Três modos: `agenda` (calendário do mês/janela com itens previstos e realizados por dia), `pendencias` (vencidos e próximos a pagar/receber + importações do WhatsApp aguardando revisão) e `alertas` (configuração de notificações por e-mail/push). É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "o que vence esta semana", "o que está atrasado", "como estão meus alertas".

Não use para:
- Lista detalhada e filtrável de contas → `buscar_contas_a_pagar` / `buscar_contas_a_receber`.
- Projeção de saldo → `projetar_fluxo_caixa`.

## Regras de negócio {#regras}

- `dias` define a janela; `limite` limita itens.

## Receitas {#receitas}

### Pendências
```json
{ "modo": "pendencias" }
```

### Agenda do mês
```json
{ "modo": "agenda", "mes": 12, "ano": 2026 }
```
