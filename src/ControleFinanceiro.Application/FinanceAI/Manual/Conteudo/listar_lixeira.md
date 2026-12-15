---
grupo: lote_lixeira_desfazer
resumo: Lista o que está na lixeira (últimos 30 dias) com os dias restantes até o expurgo.
---
## Para que serve {#para_que_serve}

Lista o que foi excluído nos últimos 30 dias (lançamentos, itens de fatura, pessoas, categorias, regras de recorrência), mais recente primeiro, com os dias que faltam para o expurgo definitivo.

## Quando usar e quando não usar {#quando_usar}

Use para achar `tipo` e `id` antes de `restaurar_da_lixeira`. Para desfazer algo gravado há menos de 60 s, `desfazer_operacao` é mais direto.

## Regras de negócio {#regras}

- `tipo` opcional: `conta_pagar`, `conta_receber`, `item_fatura`, `pessoa`, `categoria`, `recorrencia`.
- Paginação: `pagina` (padrão 1), `tamanhoPagina` (padrão 50, máximo 200).

## Receitas {#receitas}

### Tudo
```json
{}
```

### Só contas a pagar
```json
{ "tipo": "conta_pagar", "pagina": 1, "tamanhoPagina": 50 }
```

## Sequência de chamadas {#sequencia}

`listar_lixeira` → `restaurar_da_lixeira` com `tipo` + `id`.
