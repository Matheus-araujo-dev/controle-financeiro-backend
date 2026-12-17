---
grupo: consulta
resumo: Consulta conciliações bancárias (lista ou detalhe com sugestões).
---
## Para que serve {#para_que_serve}

Sem `conciliacaoId` lista as conciliações como a tela (`GET /conciliacoes/paginado`): mais recentes primeiro, paginada (`pagina`, `tamanhoPagina`, padrão 20), com `busca` no nome do arquivo e filtro `contaBancariaId`; com `conciliacaoId`, o detalhe com itens e sugestões de correspondência. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: acompanhar uma conciliação de extrato.

Não use para:
- Iniciar uma conciliação → `iniciar_conciliacao_bancaria`.
- Agir sobre um item → `gerenciar_item_conciliacao_bancaria`.
- Escolher a movimentação de um item → `listar_candidatos_conciliacao_bancaria`.

## Receitas {#receitas}

### Recentes
```json
{}
```

### Buscar pelo arquivo
```json
{ "busca": "nubank", "pagina": 1 }
```
