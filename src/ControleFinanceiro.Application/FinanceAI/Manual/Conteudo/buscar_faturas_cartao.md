---
grupo: consulta
resumo: Lista faturas de cartão (competência, vencimento, valor, status) e, opcionalmente, as compras.
---
## Para que serve {#para_que_serve}

Faturas com cartão, competência, vencimento, valor e status (aberta, fechada, paga). É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "quanto devo no cartão", achar a competência antes de pagar.

Não use para:
- Pagar/fechar → `gerenciar_fatura`.

## Regras de negócio {#regras}

- Cada fatura traz `codigoPagamento` (linha digitável ou Pix copia e cola gravado na fatura), `tipoCodigoPagamento` (`BOLETO_BANCARIO`, `BOLETO_ARRECADACAO`, `PIX_COPIA_E_COLA`, `CHAVE_PIX`), `tipoCodigoPagamentoDescricao` e `contaPagarFaturaId` (conta a pagar consolidada gerada no fechamento; `null` quando o cartão não tem recebedor e forma de pagamento padrão da fatura). Para gravar o código, `gerenciar_fatura` ação `codigo_pagamento` (administrador e membro). Fatura reaberta volta sem código.

- `incluirLancamentos: true` traz as compras (até 50, as mesmas da tela de itens da fatura, inclusive o par compra + estorno das canceladas), cada uma com `id`, `dataCompra`, `parcela`, recebedor, pagador, `gerouReembolso` e `reembolsoContaReceberIds` (contas a receber ativas do reembolso gerado pela compra), a mesma informação da coluna "Gerou reembolso" dos itens da fatura na tela. Para gerar um reembolso de uma compra, use `criar_reembolso` com `contaOrigemId` = `id` dela.
- Cada compra traz também `ehRecorrente` (gerada por/ligada a uma regra de recorrência), a mesma informação da coluna/selo **Recorrente** dos itens da fatura na tela.
- Os lançamentos aceitam os mesmos filtros da tela de itens da fatura (só valem com `incluirLancamentos: true`): `descricao` (contém, sem diferenciar maiúsculas/acentos), `recebedorIds` e `pagadorIds` (listas de IDs), `dataInicial`/`dataFinal` (data da compra, `yyyy-MM-dd`), `valorMinimo`/`valorMaximo` (valor líquido), `gerouReembolso`, `parcelado` (true = parcela de compra parcelada; false = à vista) e `recorrente`.

## Receitas {#receitas}

### Do mês com compras
```json
{ "mes": 12, "ano": 2026, "incluirLancamentos": true }
```

### Compras recorrentes acima de R$ 30 da fatura
```json
{ "mes": 12, "ano": 2026, "incluirLancamentos": true, "recorrente": true, "valorMinimo": 30 }
```
