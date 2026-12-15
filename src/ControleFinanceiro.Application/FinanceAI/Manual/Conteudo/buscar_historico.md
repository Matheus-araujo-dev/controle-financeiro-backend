---
grupo: consulta
resumo: Histórico de alterações de um registro (quem, quando, origem, antes → depois).
---
## Para que serve {#para_que_serve}

Mostra a trilha de auditoria de um registro, do mais recente para o mais antigo: ação, autor pelo nome, origem (tela, MCP, importação, recorrência automática, sistema) e campos alterados como "antes → depois". É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: saber quem alterou ou criou uma conta, pessoa, cartão, recorrência, fatura etc.

Não use para:
- Ver alterações de toda a família → `buscar_auditoria`.

## Receitas {#receitas}

### Histórico de uma pessoa pelo nome
```json
{ "tipo": "pessoas", "id": "Mercado Bom" }
```
