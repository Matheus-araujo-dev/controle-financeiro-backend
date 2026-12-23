---
grupo: cartao_fatura
resumo: Paga, fecha, estorna o pagamento, reabre (só administrador) ou grava o código de pagamento de uma fatura de cartão (administrador e membro).
---
## Para que serve {#para_que_serve}

Ações sobre uma fatura de cartão: **pagar** (liquida as compras e a conta da fatura e registra a saída na conta bancária), **fechar**, **estornar** o pagamento (cancela a saída e devolve as compras para "Em fatura") e **reabrir** uma fatura fechada; **codigo_pagamento** grava, troca ou remove o código de pagamento (boleto ou Pix) da fatura fechada ou paga. Pagar, fechar, estornar e reabrir: apenas administradores. `codigo_pagamento`: administrador e membro (Visualizador não grava).

## Quando usar e quando não usar {#quando_usar}

Use para "paguei a fatura do Nubank", "fecha a fatura de dezembro".

Não use para:
- Consultar faturas → `buscar_faturas_cartao`.
- Lançar compra → `criar_lancamento` com o cartão.
- Liquidar uma compra isolada → não existe: compras são quitadas pela fatura.

## Regras de negócio {#regras}

- Localize a fatura por `faturaId` ou por `cartao` + `competencia` (AAAA-MM; aceita MM/AAAA).
- Pagar: `contaBancaria` padrão = conta de pagamento do cartão; `dataPagamento` padrão hoje.
- Fatura fechada/paga não recebe compras novas (a compra pede `forcarProximaFatura`).
- Estornar desfaz o pagamento; reabrir volta a fatura fechada para aberta e **apaga o código de pagamento** (da fatura e da conta da fatura, que é cancelada): o boleto antigo não volta no próximo fechamento.
- Permissão: `pagar`, `fechar` (com ou sem `codigoPagamento`), `estornar` e `reabrir` exigem Administrador; `codigo_pagamento` vale também para Membro, como na tela e no `PUT /api/v1/faturas/{id}/codigo-pagamento`. Em lote, o Membro só passa se todos os itens forem `codigo_pagamento`.
- Remover (`""`/`null`) quando a fatura não tem código não é erro: a prévia traz um aviso e a confirmação conclui sem mudar nada (a API também responde 200 sem mudança).
- Código de pagamento (`codigoPagamento`): linha digitável, código de barras ou Pix copia e cola, com a mesma detecção/validação da tela e das contas a pagar. Opcional em `fechar`; na ação `codigo_pagamento` é obrigatório (`""` ou `null` remove) e só vale para fatura fechada ou paga. Não muda valor, status nem itens; a conta a pagar da fatura (se existir) recebe o mesmo código. Igual à tela: `PUT /api/v1/faturas/{id}/codigo-pagamento`.

## Receitas {#receitas}

### Pagar a fatura
```json
{ "acao": "pagar", "cartao": "Nubank", "competencia": "2026-12", "contaBancaria": "Itaú" }
```

### Fechar
```json
{ "acao": "fechar", "cartao": "Nubank", "competencia": "2026-12" }
```

### Fechar já com o boleto
```json
{ "acao": "fechar", "cartao": "Nubank", "competencia": "2026-12", "codigoPagamento": "00190.50095 40144.816069 06809.350314 3 37370000000100" }
```

### Trocar ou remover o código de uma fatura fechada
```json
{ "acao": "codigo_pagamento", "faturaId": "<ID da fatura>", "codigoPagamento": "000201...6304ABCD" }
```
```json
{ "acao": "codigo_pagamento", "faturaId": "<ID da fatura>", "codigoPagamento": "" }
```

### Estornar o pagamento
```json
{ "acao": "estornar", "faturaId": "<ID da fatura>" }
```

### Reabrir
```json
{ "acao": "reabrir", "cartao": "Inter", "competencia": "2026-11" }
```

### Lote: pagar duas faturas
```json
{ "itens": [ { "acao": "pagar", "cartao": "Nubank", "competencia": "2026-12" }, { "acao": "pagar", "cartao": "Inter", "competencia": "2026-12" } ] }
```

## Erros comuns {#erros_comuns}

- Competência errada (mês da compra × mês da fatura): confira com `buscar_faturas_cartao`.
- Papel Membro em `pagar`/`fechar`/`estornar`/`reabrir` → `PERMISSAO` (precisa de administrador). `codigo_pagamento` é permitido ao Membro.
- `codigo_pagamento` em fatura aberta → feche antes (ou envie o código no `fechar`).

## Sequência de chamadas {#sequencia}

`buscar_faturas_cartao` → `gerenciar_fatura` → "sim" → `confirmacao`.
