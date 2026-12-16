---
grupo: consulta
resumo: Lista contas a receber com filtros ricos e paginação.
---
## Para que serve {#para_que_serve}

Lista contas a receber individuais (descrição, valor, vencimento, status, pagador, responsável, forma, categoria), com os filtros da tela e paginação. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "o que tenho a receber", achar o ID de uma receita.

Não use para:
- Totais do mês → `buscar_resumo_mensal`.

## Regras de negócio {#regras}

- Sem período e sem status, o padrão é o da tela: todos os vencimentos, Pendente+Vencida. Filtros multi-ID `pessoaIds`, `responsavelIds`, `formaPagamentoIds`; ordenação `ordenarPor`/`direcao`. Cada item traz `valorPago`/`saldo`, `contaVinculadaId` e `participantes`.
- **Mesma consulta da tela/API** (`ContaReceberQueryService`, `GET /contas-receber`): mesmos filtros, regra de status, ordenação e `resumo`; `totalValor` é o `summary.valorTotal` da tela.
- Filtros de texto não diferenciam maiúsculas. `parcelado` (true/false) filtra parceladas ou à vista.
- Mesmos filtros de `buscar_contas_a_pagar` (sem cartão).

## Receitas {#receitas}

### Do mês
```json
{ "mes": 12, "ano": 2026 }
```
