---
grupo: consulta
resumo: Lista investimentos da família.
---
## Para que serve {#para_que_serve}

Mesma listagem da tela Investimentos e do card do Dashboard (`GET /investimentos`), com os filtros da tela: busca, tipo, encerrado e conta vinculada. Padrão: não encerrados, como o dashboard. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "quanto tenho investido".

Não use para:
- Registrar/atualizar → `gerenciar_investimento`.

## Regras de negócio {#regras}

- `encerrado` (padrão false), `incluirEncerrados`, `tipo`, `busca`, `contaBancariaVinculadaId`.

## Receitas {#receitas}

### Ativos
```json
{}
```

### Só encerrados
```json
{ "encerrado": true }
```
