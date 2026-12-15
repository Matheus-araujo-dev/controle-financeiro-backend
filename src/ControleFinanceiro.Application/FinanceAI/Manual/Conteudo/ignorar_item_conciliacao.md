---
grupo: cartao_fatura
resumo: Marca um item da fatura como não relevante.
---
## Para que serve {#para_que_serve}

Ignora o item na conciliação.

## Quando usar e quando não usar {#quando_usar}

Use para: o usuário não quer lançar o item.

Não use para:
- Lançar → `criar_item_conciliacao`.

## Receitas {#receitas}

### Ignorar
```json
{ "faturaId": "<ID>", "conciliacaoId": "<ID>", "itemId": "<ID>" }
```
