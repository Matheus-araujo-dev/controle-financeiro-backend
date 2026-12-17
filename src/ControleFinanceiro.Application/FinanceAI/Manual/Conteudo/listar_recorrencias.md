---
grupo: consulta
resumo: Regras de recorrência, horizonte e códigos por competência.
---
## Para que serve {#para_que_serve}

Regras (descrição, valor, tipo, dia, status) e o horizonte da família; códigos de pagamento por mês das recorrências a pagar. Reembolsos recorrentes vêm como itens a receber (`categoria: "ReembolsoRecorrente"`) ligados à despesa de origem (`recorrenciaDespesaId`), com as ocorrências geradas — o mesmo mapa da tela de recorrências. O valor, a descrição e o responsável vêm do **modelo** da regra (de onde nascem as próximas ocorrências), não da conta de origem. Verificador de saúde: regras cujo modelo não tem membro responsável (pagador da conta a pagar / recebedor da conta a receber) vêm com `semResponsavel: true` e entram em `alertas`; corrija com `alterar_lancamento` numa ocorrência em aberto, informando o responsável e `escopoRecorrencia: "EstaEFuturas"`. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: achar o `recorrenciaId`; ver o horizonte; ver os reembolsos recorrentes (editar → `gerenciar_reembolso_recorrente`; cancelar os futuros → `cancelar_reembolso` com o `grupoReembolsoId`).

Não use para:
- Agir sobre a regra → `gerenciar_recorrencia`.

## Receitas {#receitas}

### Ativas a pagar
```json
{ "apenasAtivas": true, "tipo": "pagar" }
```
