---
grupo: cartao_fatura
resumo: Paga, fecha, estorna o pagamento ou reabre uma fatura de cartão (só administrador).
---
## Para que serve {#para_que_serve}

Ações sobre uma fatura de cartão: **pagar** (liquida as compras e a conta da fatura e registra a saída na conta bancária), **fechar**, **estornar** o pagamento (cancela a saída e devolve as compras para "Em fatura") e **reabrir** uma fatura fechada. Apenas administradores.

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
- Estornar desfaz o pagamento; reabrir volta a fatura fechada para aberta.

## Receitas {#receitas}

### Pagar a fatura
```json
{ "acao": "pagar", "cartao": "Nubank", "competencia": "2026-12", "contaBancaria": "Itaú" }
```

### Fechar
```json
{ "acao": "fechar", "cartao": "Nubank", "competencia": "2026-12" }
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
- Papel Membro → precisa de administrador.

## Sequência de chamadas {#sequencia}

`buscar_faturas_cartao` → `gerenciar_fatura` → "sim" → `confirmacao`.
