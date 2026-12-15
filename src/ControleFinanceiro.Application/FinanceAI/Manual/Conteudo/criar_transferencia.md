---
grupo: lancamentos
resumo: Transfere dinheiro entre duas contas bancárias da família (não é despesa nem receita).
---
## Para que serve {#para_que_serve}

Move saldo entre duas contas bancárias da família ("passei 500 do Itaú para a poupança"). Não é despesa nem receita: não entra em relatórios de gastos.

## Quando usar e quando não usar {#quando_usar}

Não use para pagar alguém (→ `criar_lancamento`), receber de alguém (→ `criar_recebimento`) ou pagar fatura de cartão (→ `gerenciar_fatura`).

## Regras de negócio {#regras}

- `contaOrigem`, `contaDestino` e `valor` são obrigatórios; origem ≠ destino; `data` padrão hoje.
- Consulta: `buscar_transferencias`.

## Receitas {#receitas}

### Transferência simples
```json
{ "contaOrigem": "Itaú", "contaDestino": "Poupança", "valor": 500.00 }
```

### Com data e descrição
```json
{ "contaOrigem": "Nubank", "contaDestino": "Itaú", "valor": 1200.00, "data": "2026-12-01", "descricao": "Reserva de emergência" }
```

## Erros comuns {#erros_comuns}

- Usar transferência para registrar gasto → use `criar_lancamento`.

## Sequência de chamadas {#sequencia}

`criar_transferencia` → resumo → "sim" → `confirmacao`.
