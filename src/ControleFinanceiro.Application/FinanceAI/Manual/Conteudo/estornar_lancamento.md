---
grupo: lancamentos
resumo: Estorna a baixa de uma conta paga/recebida: a conta volta a ficar em aberto.
---
## Para que serve {#para_que_serve}

Desfaz o **pagamento/recebimento** de uma conta já baixada (liquidada ou com pagamento parcial): as movimentações da baixa são canceladas e a conta volta a ficar em aberto pelo valor total. Numa compra de cartão liquidada, ela volta para "em fatura" e, se a fatura estava paga, a fatura é reaberta.

## Quando usar e quando não usar {#quando_usar}

Use quando a baixa foi feita por engano, ou antes de alterar, cancelar ou excluir um lançamento pago.

Não use para:
- Cancelar a conta → `cancelar_lancamento` (depois do estorno, se estava paga).
- Estornar o pagamento da fatura inteira → `gerenciar_fatura` `acao: "estornar"`.
- Desfazer uma baixa recém-feita (até 60 s) → `desfazer_operacao` também serve.

## Regras de negócio {#regras}

- Só conta **liquidada** ou com **pagamento parcial**.
- Compra em fatura fechada ou paga é bloqueada.
- Não tem campos além do `id` (e `tipo` opcional).

## Receitas {#receitas}

### Estornar
```json
{ "id": "<ID da conta>" }
```

### Estornar uma receita
```json
{ "id": "<ID da conta a receber>", "tipo": "receber" }
```

## Erros comuns {#erros_comuns}

- Conta em aberto ("Pendente") → não há baixa para estornar.
- Querer mudar o valor pago → estorne e baixe de novo com `liquidar_lancamento`.

## Sequência de chamadas {#sequencia}

`buscar_contas_a_pagar` (status liquidada) → `estornar_lancamento` → "sim" → `confirmacao` → (opcional) `alterar_lancamento`/`cancelar_lancamento`/`liquidar_lancamento`.
