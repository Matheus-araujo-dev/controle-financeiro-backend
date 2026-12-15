---
grupo: consulta
resumo: Lista anexos de uma conta a pagar/receber, fatura ou compra planejada.
---
## Para que serve {#para_que_serve}

Lista os anexos (nome, tipo, tamanho, URL) de uma entidade. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "tem comprovante nessa conta?".

Não use para:
- Anexar, baixar ou excluir → `gerenciar_anexos`.

## Regras de negócio {#regras}

- `tipoEntidade`: contas-pagar, contas-receber, faturas, compras-planejadas; `entidadeId` obrigatório.

## Receitas {#receitas}

### Anexos de uma conta
```json
{ "tipoEntidade": "contas-pagar", "entidadeId": "<ID da conta>" }
```
