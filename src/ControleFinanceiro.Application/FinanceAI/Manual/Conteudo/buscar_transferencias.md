---
grupo: consulta
resumo: Lista transferências entre contas.
---
## Para que serve {#para_que_serve}

Transferências com filtros e paginação. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: conferir transferências.

Não use para:
- Criar → `criar_transferencia`.

## Regras de negócio {#regras}

- `contaOrigemId` e `contaDestinoId` filtram cada lado separadamente (como `GET /transferencias`).
- **Mesma listagem da tela/API** (`TransferenciaAppService`, `GET /transferencias`): mesma ordenação (data mais recente primeiro). `contaBancariaId` filtra origem ou destino; `busca` procura na descrição sem diferenciar maiúsculas.
- Sem `incluirCanceladas`, as canceladas ficam fora. `totalTransferido` soma só as não canceladas do filtro inteiro (não só da página) e vem do mesmo serviço (`totalTransferido` da API).

## Receitas {#receitas}

### Período
```json
{ "dataInicio": "2026-12-01", "dataFim": "2026-12-31" }
```
