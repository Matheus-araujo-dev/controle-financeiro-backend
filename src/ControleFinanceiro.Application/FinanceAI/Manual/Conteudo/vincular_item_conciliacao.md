---
grupo: cartao_fatura
resumo: Vincula um item da fatura a um lançamento existente.
---
## Para que serve {#para_que_serve}

Liga o item ao lançamento já existente, ajusta valor se preciso, pode gerar reembolso e aprende o estabelecimento.

## Quando usar e quando não usar {#quando_usar}

Use para: o item já foi lançado.

Não use para:
- Item sem lançamento → `criar_item_conciliacao`.

## Regras de negócio {#regras}

- Parcela divergente exige `aceitarParcelaDivergente: true`.

## Receitas {#receitas}

### Vincular
```json
{ "faturaId": "<ID>", "conciliacaoId": "<ID>", "itemId": "<ID>", "contaPagarId": "<ID da conta>", "valorEsperadoSistema": 58.90, "usarValorFatura": true }
```
