---
grupo: lancamentos
resumo: Cancela uma conta a pagar/receber mantendo o histórico (Membro e administrador, como na tela).
---
## Para que serve {#para_que_serve}

Cancela uma conta a pagar ou a receber pelas regras da tela: a conta fica **Cancelada** e continua no histórico. Pode cancelar junto as parcelas seguintes, pausar a recorrência, cancelar a compra planejada de origem e a conta vinculada. Em lançamento parcelado com parcelas seguintes (inclusive a 1ª parcela), a escolha `cancelarParcelasFuturas` é obrigatória, como na tela: sem ela a prévia pergunta "só esta" ou "esta e as seguintes". Membro e administrador podem cancelar, como na tela.

## Quando usar e quando não usar {#quando_usar}

Use quando a conta não vai mais acontecer mas deve ficar registrada ("cancelei a assinatura", "a compra foi desfeita").

Não use para:
- Lançamento feito por engano/duplicado (que deve sumir) → `excluir_lancamento` (lixeira por 30 dias).
- Conta já paga → `estornar_lancamento` antes.
- Encerrar uma recorrência inteira → `gerenciar_recorrencia` (`encerrar`/`pausar`).
- Desfazer algo recém-gravado → `desfazer_operacao` (60 s).

## Regras de negócio {#regras}

- Conta **liquidada** não pode ser cancelada: estorne antes. Com **pagamento parcial**, só o restante é cancelado e a conta fica liquidada pelo valor pago.
- Compra em fatura fechada ou paga não pode ser cancelada.
- `cancelarParcelasFuturas`: padrão sim na 1ª parcela, não nas demais.
- `pausarRecorrencia: true` pausa a regra e cancela as ocorrências futuras não pagas (padrão: não).
- `cancelarPlanejamento: true` cancela também a compra planejada de origem (padrão: ela volta a "planejada").
- `cancelarContaVinculada: true` cancela também a conta vinculada (reembolso).

## Diferenças: cancelar × excluir × estornar {#diferencas}

| | Cancelar | Excluir | Estornar |
|---|---|---|---|
| O que acontece | conta fica Cancelada, no histórico | vai para a lixeira (30 dias), some dos relatórios | desfaz só o pagamento; conta volta a aberta |
| Conta paga | não (estorne antes) | não (estorne antes) | é para conta paga |
| Ferramenta | `cancelar_lancamento` | `excluir_lancamento` | `estornar_lancamento` |

## Receitas {#receitas}

### Cancelar uma conta
```json
{ "id": "<ID da conta>" }
```

### Cancelar parcela e as seguintes
```json
{ "id": "<ID da parcela 3>", "cancelarParcelasFuturas": true }
```

### Cancelar e pausar a recorrência
```json
{ "id": "<ID da ocorrência>", "pausarRecorrencia": true }
```

### Lote
```json
{ "itens": [ { "id": "<ID 1>" }, { "id": "<ID 2>", "tipo": "receber" } ] }
```

## Erros comuns {#erros_comuns}

- "Lançamento liquidado não pode ser cancelado" → `estornar_lancamento` primeiro.
- `cancelarContaVinculada` sem conta vinculada → remova o campo.
- Papel Visualizador → somente leitura (`codigo: "PERMISSAO"`).

## Sequência de chamadas {#sequencia}

`buscar_contas_a_pagar`/`buscar_contas_a_receber` → (se paga) `estornar_lancamento` → `cancelar_lancamento` → "sim" → `cancelar_lancamento` com `confirmacao`.
