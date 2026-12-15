---
grupo: lancamentos
resumo: Exclui um lançamento para a lixeira (30 dias) ou remove uma compra da fatura aberta.
---
## Para que serve {#para_que_serve}

Exclui uma conta a pagar, conta a receber ou item de fatura de cartão para a **lixeira** (restaurável por 30 dias). Com `acao: "remover_da_fatura"`, tira uma compra de cartão da fatura aberta (e as parcelas futuras).

## Quando usar e quando não usar {#quando_usar}

Use para lançamentos feitos por engano ou duplicados.

Não use para:
- Conta que não vai acontecer mas deve ficar no histórico → `cancelar_lancamento`.
- Conta paga → `estornar_lancamento` antes.
- Algo gravado há menos de 60 s → `desfazer_operacao` desfaz exatamente a operação.

## Regras de negócio {#regras}

- Só sem pagamento (estorne antes) e sem vínculo (plano, reembolso, conciliação).
- `tipo`: `pagar` (inclui item de fatura) ou `receber`. `acao` padrão `excluir`; `remover_da_fatura` só para conta a pagar de cartão.
- Vai para a lixeira: `listar_lixeira` mostra, `restaurar_da_lixeira` traz de volta em até 30 dias.

## Receitas {#receitas}

### Excluir uma despesa
```json
{ "lancamentoId": "<ID da conta>", "tipo": "pagar" }
```

### Remover compra da fatura aberta
```json
{ "acao": "remover_da_fatura", "tipo": "pagar", "lancamentoId": "<ID da compra>" }
```

### Lote de exclusões
```json
{ "itens": [ { "lancamentoId": "<ID 1>", "tipo": "pagar" }, { "lancamentoId": "<ID 2>", "tipo": "pagar" }, { "lancamentoId": "<ID 3>", "tipo": "receber" } ], "atomico": false }
```

## Erros comuns {#erros_comuns}

- Lançamento pago → estorne antes.
- Lançamento com vínculo (reembolso, plano, conciliação) → cancele o vínculo ou use `cancelar_lancamento`.
- Campo `id` em vez de `lancamentoId` → recusado (veja Campos).

## Sequência de chamadas {#sequencia}

`buscar_contas_a_pagar` → `excluir_lancamento` → "sim" → `confirmacao` → (se precisar voltar) `restaurar_da_lixeira` ou `desfazer_operacao` com o `operacaoId`.
