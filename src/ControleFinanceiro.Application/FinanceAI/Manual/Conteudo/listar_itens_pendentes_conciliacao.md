---
grupo: cartao_fatura
resumo: Itens pendentes de uma conciliação de fatura, com candidatos.
---
## Para que serve {#para_que_serve}

Itens ainda não resolvidos, com candidatos de correspondência e preferências aprendidas. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: conciliar item a item.

Não use para:
- Iniciar → `iniciar_conciliacao_fatura`.

## Receitas {#receitas}

### Próximo item
```json
{ "conciliacaoId": "<ID>", "faturaId": "<ID>", "apenasProximo": true }
```
