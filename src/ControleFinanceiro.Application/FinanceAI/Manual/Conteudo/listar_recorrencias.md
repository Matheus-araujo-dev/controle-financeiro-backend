---
grupo: consulta
resumo: Regras de recorrência, horizonte e códigos por competência.
---
## Para que serve {#para_que_serve}

Regras (descrição, valor, tipo, dia, status) e o horizonte da família; códigos de pagamento por mês das recorrências a pagar. Reembolsos recorrentes vêm como itens a receber (`categoria: "ReembolsoRecorrente"`) ligados à despesa de origem (`recorrenciaDespesaId`), com as ocorrências geradas — o mesmo mapa da tela de recorrências. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: achar o `recorrenciaId`; ver o horizonte; ver os reembolsos recorrentes (editar → `gerenciar_reembolso_recorrente`; cancelar os futuros → `cancelar_reembolso` com o `grupoReembolsoId`).

Não use para:
- Agir sobre a regra → `gerenciar_recorrencia`.

## Receitas {#receitas}

### Ativas a pagar
```json
{ "apenasAtivas": true, "tipo": "pagar" }
```
