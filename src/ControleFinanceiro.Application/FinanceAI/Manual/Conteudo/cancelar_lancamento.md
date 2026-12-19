---
grupo: lancamentos
resumo: Cancela uma conta a pagar/receber mantendo o histórico (Membro e administrador, como na tela).
---
## Para que serve {#para_que_serve}

Cancela uma conta a pagar ou a receber pelas regras da tela: a conta fica **Cancelada** e continua no histórico. Pode cancelar junto as parcelas seguintes, pausar a recorrência, cancelar a compra planejada de origem e a conta vinculada. Em lançamento parcelado com parcelas seguintes (inclusive a 1ª parcela), a escolha `cancelarParcelasFuturas` é obrigatória, como na tela: sem ela a prévia pergunta "só esta" ou "esta e as seguintes". Do mesmo jeito, conta de **recorrência** exige `pausarRecorrencia` e conta gerada de **compra planejada** exige `cancelarPlanejamento`: sem a escolha, a ferramenta devolve a pergunta (as mesmas da tela) e não grava. Não há valor padrão. Membro e administrador podem cancelar, como na tela.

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
- `cancelarParcelasFuturas`: obrigatório quando há parcelas seguintes (inclusive na 1ª parcela).
- `pausarRecorrencia` (só em conta recorrente, `ehRecorrente`, esteja a recorrência ativa ou pausada; obrigatório, sem padrão): `true` pausa a regra e cancela as ocorrências futuras não pagas; `false` cancela só este lançamento e não altera a recorrência: se estiver ativa, continua gerando contas; se estiver pausada, segue pausada. A prévia mostra a escolha e o aviso "A recorrência não é alterada: se estiver ativa, as próximas contas seguem sendo geradas; se estiver pausada, continua pausada."
- `cancelarPlanejamento` (só em conta gerada de compra planejada, obrigatório, sem padrão): `true` cancela também a compra planejada; `false` a devolve a "planejada".
- Ordem das perguntas, como na tela: compra planejada, recorrência, parcelas. Com pagamento parcial nenhuma delas se aplica (só o restante é cancelado).
- A API (`POST …/{id}/cancelar`) aplica a mesma regra: sem `PausarRecorrenciaRelacionada`/`CancelarPlanejamentoRelacionado` quando se aplicam, responde 400.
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

### Cancelar só esta ocorrência (a recorrência continua)
```json
{ "id": "<ID da ocorrência>", "pausarRecorrencia": false }
```

### Cancelar conta de compra planejada, devolvendo a compra a "planejada"
```json
{ "id": "<ID da conta>", "cancelarPlanejamento": false }
```

### Lote
```json
{ "itens": [ { "id": "<ID 1>" }, { "id": "<ID 2>", "tipo": "receber" } ] }
```

### Lote com as escolhas
Cada item leva as próprias escolhas, pelas mesmas regras do cancelamento individual. O item que precisar de uma escolha e não a tiver é recusado na prévia com a pergunta que falta (nunca escolha pelo usuário): pergunte e repita esse item com a resposta.
```json
{ "itens": [
  { "id": "<ID da ocorrência recorrente>", "pausarRecorrencia": true },
  { "id": "<ID da conta de compra planejada>", "cancelarPlanejamento": false },
  { "id": "<ID da parcela 2 de 5>", "cancelarParcelasFuturas": true },
  { "id": "<ID de conta planejada, recorrente e parcelada>", "cancelarPlanejamento": true, "pausarRecorrencia": false, "cancelarParcelasFuturas": false },
  { "id": "<ID 5>", "tipo": "receber" }
] }
```

## Erros comuns {#erros_comuns}

- "Lançamento liquidado não pode ser cancelado" → `estornar_lancamento` primeiro.
- `cancelarContaVinculada` sem conta vinculada → remova o campo.
- Status `incompleto` pedindo `pausarRecorrencia` ou `cancelarPlanejamento` → pergunte ao usuário e repita com a escolha dele (nunca escolha por ele).
- Papel Visualizador → somente leitura (`codigo: "PERMISSAO"`).

## Sequência de chamadas {#sequencia}

`buscar_contas_a_pagar`/`buscar_contas_a_receber` → (se paga) `estornar_lancamento` → `cancelar_lancamento` → "sim" → `cancelar_lancamento` com `confirmacao`.
