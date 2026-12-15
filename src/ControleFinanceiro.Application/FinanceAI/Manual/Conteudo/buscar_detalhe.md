---
grupo: consulta
resumo: Detalhe completo de um registro pelo ID (conta, plano, investimento, compra planejada).
---
## Para que serve {#para_que_serve}

Devolve o detalhe igual à tela: categoria, pagador, rateios, reembolso, recorrência, participantes da conta única, link, observação. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: conferir um lançamento antes de alterar; achar `grupoReembolsoId`.

Não use para:
- Buscar por texto → `buscar_contas_a_pagar`.

## Receitas {#receitas}

### Conta a pagar
```json
{ "tipo": "conta_pagar", "id": "<ID da conta>" }
```
