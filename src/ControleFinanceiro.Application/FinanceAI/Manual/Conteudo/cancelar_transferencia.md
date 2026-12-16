---
grupo: lancamentos
resumo: Cancela uma transferência entre contas (as duas movimentações juntas).
---
## Para que serve {#para_que_serve}

Cancela uma transferência entre contas, como o botão **Cancelar transferência** do detalhe da movimentação na tela (web e PWA): a saída e a entrada ficam canceladas e saem do saldo. Pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: desfazer uma transferência lançada por engano.

Não use para:
- Corrigir valor, data ou contas → `editar_transferencia`.
- Movimentação de conta a pagar/receber ou fatura → `estornar_lancamento`.

## Regras de negócio {#regras}

- `id` é obrigatório: ID da transferência ou de qualquer uma das duas movimentações.
- Recusa transferência já cancelada, conciliada com o extrato bancário (desfaça a conciliação do item antes, com `gerenciar_item_conciliacao_bancaria` acao=desfazer) e de mês fechado — as mesmas recusas da tela e da API (`POST /transferencias/{id}/cancelar`).

## Receitas {#receitas}

### Cancelar
```json
{ "id": "3f1c2b8e-5a4d-4c7b-9e21-0a6b7c8d9e10" }
```
