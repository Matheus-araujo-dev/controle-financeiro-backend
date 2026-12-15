---
grupo: recorrencia_reembolso
resumo: Gera contas a receber de reembolso a partir de uma conta a pagar (só administrador).
---
## Para que serve {#para_que_serve}

A partir de uma despesa existente, gera contas a receber para quem vai reembolsar; `parcelarIgual: true` usa as datas das parcelas originais.

## Quando usar e quando não usar {#quando_usar}

Use para: "a Ana vai me devolver metade do mercado".

Não use para:
- A partir de conta a receber → `criar_reembolso_conta_receber`.
- Dividir um gasto entre membros no próprio lançamento → `divisaoEntrePagadores` em `criar_lancamento`.

## Regras de negócio {#regras}

- Cancelar depois → `cancelar_reembolso`.

## Receitas {#receitas}

### Reembolso de metade
```json
{ "contaOrigemId": "<ID da conta a pagar>", "valorTotal": 150.00, "pagadoresIds": ["Ana"], "formaPagamentoId": "Pix", "descricao": "Reembolso mercado", "rateios": [ { "contaGerencialId": "Reembolsos", "valor": 150.00 } ] }
```
