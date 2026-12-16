---
grupo: consulta
resumo: Planos de poupança com progresso.
---
## Para que serve {#para_que_serve}

Mesma listagem da tela Planos e do card do Dashboard (`GET /planos`): valor mensal, parcelas pagas, acumulado e progresso. Padrão igual ao card do dashboard: não cancelados, **inclusive os concluídos**. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: acompanhar planos.

Não use para:
- Gerenciar → `gerenciar_plano`.

## Regras de negócio {#regras}

- `cancelado` (padrão false), `incluirCancelados`, `busca` e `contaBancariaCaixaId`: os filtros da tela.

## Receitas {#receitas}

### Como no dashboard
```json
{}
```

### Só cancelados
```json
{ "cancelado": true }
```
