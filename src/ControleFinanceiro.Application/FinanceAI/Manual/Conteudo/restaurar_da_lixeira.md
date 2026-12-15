---
grupo: lote_lixeira_desfazer
resumo: Restaura um item da lixeira (com o que saiu junto).
---
## Para que serve {#para_que_serve}

Traz de volta um item excluído (dentro dos 30 dias), junto com o que saiu com ele: ocorrências da recorrência, memórias de estabelecimento da pessoa e cadastros referenciados que também estejam na lixeira.

## Quando usar e quando não usar {#quando_usar}

Use quando o usuário quer recuperar algo excluído. Para algo gravado há menos de 60 s, `desfazer_operacao` desfaz a operação inteira.

## Regras de negócio {#regras}

- `tipo` e `id` exatamente como em `listar_lixeira`.
- Depois de 30 dias o item é expurgado e não pode ser restaurado.
- Aceita lote (`itens`).

## Receitas {#receitas}

### Ver a lixeira
```json listar_lixeira
{ "tipo": "conta_pagar" }
```

### Restaurar da lixeira
```json
{ "tipo": "conta_pagar", "id": "<ID do item na lixeira>" }
```

### Restaurar vários
```json
{ "itens": [ { "tipo": "conta_pagar", "id": "<ID 1>" }, { "tipo": "pessoa", "id": "<ID 2>" } ] }
```

## Erros comuns {#erros_comuns}

- `tipo` diferente do listado → copie de `listar_lixeira`.

## Sequência de chamadas {#sequencia}

`listar_lixeira` → `restaurar_da_lixeira` → "sim" → `confirmacao`.
