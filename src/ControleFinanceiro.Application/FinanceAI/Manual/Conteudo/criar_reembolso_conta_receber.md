---
grupo: recorrencia_reembolso
resumo: Gera contas a pagar de reembolso a partir de uma conta a receber (só administrador).
---
## Para que serve {#para_que_serve}

A partir de uma receita existente (mesmo já recebida), gera contas a pagar para os recebedores responsáveis.

## Quando usar e quando não usar {#quando_usar}

Use para: repassar parte de um recebimento.

Não use para:
- A partir de conta a pagar → `criar_reembolso`.

## Receitas {#receitas}

### Repasse
```json
{ "contaOrigemId": "<ID da conta a receber>", "valorTotal": 500.00, "recebedoresIds": ["Pedro"], "formaPagamentoId": "Pix", "descricao": "Repasse aluguel", "rateios": [ { "contaGerencialId": "Repasses", "valor": 500.00 } ] }
```
