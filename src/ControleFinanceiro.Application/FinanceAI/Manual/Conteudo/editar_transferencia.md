---
grupo: lancamentos
resumo: Edita uma transferência entre contas (data, valor, contas e observação), nas duas movimentações juntas.
---
## Para que serve {#para_que_serve}

Corrige uma transferência entre contas já registrada: data, valor, conta de origem, conta de destino e observação. A saída e a entrada mudam juntas.

## Quando usar e quando não usar {#quando_usar}

Use só para transferências. Movimentação de conta a pagar/receber, fatura ou compra no cartão não é editada aqui (→ `estornar_lancamento` e lançar de novo; conta em aberto → `alterar_lancamento`).

## Regras de negócio {#regras}

- `id` é obrigatório: ID da transferência ou de qualquer uma das duas movimentações (saída ou entrada). Envie só os campos que mudam.
- Bloqueios: movimentação que não é transferência ("Movimentações vinculadas a contas/faturas não podem ser editadas; use o estorno."), transferência cancelada, transferência conciliada com extrato (desfaça a conciliação do item com `gerenciar_item_conciliacao_bancaria` acao=desfazer), e mês fechado (o da data antiga e o da data nova precisam estar abertos).
- Origem ≠ destino, valor > 0; conta nova precisa estar ativa.
- O histórico fica na auditoria da transferência. Consulta: `buscar_transferencias`.

## Receitas {#receitas}

### Corrigir o valor
```json
{ "id": "3f1c2b8e-5a4d-4c7b-9e21-0a6b7c8d9e10", "valor": 550.00 }
```

### Trocar a conta de destino e a data
```json
{ "id": "3f1c2b8e-5a4d-4c7b-9e21-0a6b7c8d9e10", "contaDestino": "Poupança", "data": "2026-12-05", "observacao": "Reserva" }
```

## Erros comuns {#erros_comuns}

- Tentar editar a baixa de uma conta → use `estornar_lancamento`.
- Mês fechado → reabra o fechamento (administrador) antes.

## Sequência de chamadas {#sequencia}

`buscar_transferencias` → `editar_transferencia` → resumo → "sim" → `confirmacao`.
