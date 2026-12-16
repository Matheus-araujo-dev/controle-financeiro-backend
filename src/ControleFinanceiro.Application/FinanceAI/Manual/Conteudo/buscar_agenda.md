---
grupo: consulta
resumo: Agenda de vencimentos, pendências e configuração de alertas.
---
## Para que serve {#para_que_serve}

Três modos, sobre a MESMA lista de pendências que alimenta os blocos Agenda e Pendências e os totais A pagar/A receber do dashboard (saldo em aberto; compras no cartão entram pela fatura, uma vez; fatura sem conta consolidada entra pelo valor da fatura): `agenda` (o que vence no mês de referência, por dia, com o total das vencidas à parte; a tela mostra os 10 primeiros, aqui vêm todos até `limite`), `pendencias` (vencidas e a vencer até hoje + `dias`, com os totais, + importações do WhatsApp aguardando revisão) e `alertas` (configuração de notificações por e-mail/push). É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "o que vence esta semana", "o que está atrasado", "como estão meus alertas".

Não use para:
- Lista detalhada e filtrável de contas → `buscar_contas_a_pagar` / `buscar_contas_a_receber`.
- Projeção de saldo → `projetar_fluxo_caixa`.

## Regras de negócio {#regras}

- `dias` define a janela das pendências (0 a 365); `limite` limita itens por grupo.
- `contaBancariaIds`: filtro de contas do dashboard (entram as da conta e as sem conta definida).
- Recorrências ainda não geradas não entram (estão na aba Previsões: `buscar_dashboard` `central_previsao_itens`).

## Receitas {#receitas}

### Pendências
```json
{ "modo": "pendencias" }
```

### Agenda do mês
```json
{ "modo": "agenda", "mes": 12, "ano": 2026 }
```
