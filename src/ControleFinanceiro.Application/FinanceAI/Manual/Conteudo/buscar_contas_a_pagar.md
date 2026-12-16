---
grupo: consulta
resumo: Lista contas a pagar com filtros ricos e paginação (inclui código de pagamento).
---
## Para que serve {#para_que_serve}

Lista contas a pagar individuais (descrição, valor, vencimento, status, recebedor, responsável, forma, categoria, código de pagamento efetivo — o da conta ou a chave Pix padrão do recebedor; se o recebedor tem várias chaves e nenhuma padrão, não há código efetivo até escolher a padrão em `gerenciar_pessoa`), com os filtros da tela e paginação. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "o que tenho a pagar", "quais contas vencem essa semana", achar o ID antes de alterar/liquidar/cancelar/excluir.

Não use para:
- Totais do mês → `buscar_resumo_mensal`.
- Compras agrupadas por fatura → `buscar_faturas_cartao`.

## Regras de negócio {#regras}

- Sem período e sem status, o padrão é o da tela: todos os vencimentos, Pendente+Vencida. Filtros multi-ID `pessoaIds`, `responsavelIds`, `formaPagamentoIds`; ordenação `ordenarPor`/`direcao`. Cada item traz `valorPago`/`saldo` (parcial), `contaVinculadaId` (reembolso) e `participantes`.
- **Mesma consulta da tela/API** (`ContaPagarQueryService`, `GET /contas-pagar`): mesmos filtros, mesma regra de status (pendente com vencimento passado aparece como Vencida), mesma ordenação (vencimento, descrição) e o mesmo `resumo` (total, pendente, vencido, vence hoje, liquidado). O `totalValor` é o `summary.valorTotal` da tela.
- Compra de cartão só aparece com status `em_fatura` (as já pagas estão na conta da fatura), como na tela.
- Filtros de texto (descrição, pessoa, responsável, forma, cartão, categoria, busca) não diferenciam maiúsculas. `parcelado` (true/false) filtra parceladas ou à vista.
- Filtros: mês/ano, `status`/`statuses`, pessoa, responsável, forma, categoria, cartão, documento, faixas de vencimento/emissão e de valor, `recorrente`, `busca`.
- `pagina`/`limite` (até 1000) para enumerar o período inteiro.

## Receitas {#receitas}

### Mês atual em aberto
```json
{ "mes": 12, "ano": 2026, "status": "pendente" }
```

### Procurar por texto
```json
{ "busca": "internet" }
```
