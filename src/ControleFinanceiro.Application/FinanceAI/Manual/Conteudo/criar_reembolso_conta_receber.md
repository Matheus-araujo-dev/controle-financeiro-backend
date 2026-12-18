---
grupo: recorrencia_reembolso
resumo: Gera contas a pagar de reembolso a partir de uma conta a receber (Membro e administrador, como na tela).
---
## Para que serve {#para_que_serve}

A partir de uma receita existente (mesmo já recebida), gera contas a pagar para os recebedores responsáveis.

## Quando usar e quando não usar {#quando_usar}

Use para: repassar parte de um recebimento.

Não use para:
- A partir de conta a pagar → `criar_reembolso`.

## Regras de negócio {#regras}

- `pagadorId` é o membro que paga o repasse (nome ou ID). Sem informar, herda o recebedor/responsável da conta a receber de origem; o resumo de confirmação mostra quem paga.
- Com `parcelarIgual: true` numa receita parcelada, a parcela do mês atual nasce *Pendente* e as seguintes *Futuro*, virando *Pendente* quando o mês chega.
- Cancelar depois → `cancelar_reembolso`.

## Receitas {#receitas}

### Repasse
```json
{ "contaOrigemId": "<ID da conta a receber>", "valorTotal": 500.00, "recebedoresIds": ["Pedro"], "formaPagamentoId": "Pix", "descricao": "Repasse aluguel", "rateios": [ { "contaGerencialId": "Repasses", "valor": 500.00 } ] }
```

### Repasse parcelado igual, com pagador
```json
{ "contaOrigemId": "<ID de uma parcela da receita>", "parcelarIgual": true, "valorTotal": 500.00, "recebedoresIds": ["Pedro"], "pagadorId": "Matheus", "formaPagamentoId": "Pix", "descricao": "Repasse aluguel", "rateios": [ { "contaGerencialId": "Repasses", "valor": 500.00 } ] }
```
