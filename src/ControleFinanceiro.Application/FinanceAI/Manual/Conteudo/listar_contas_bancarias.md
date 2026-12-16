---
grupo: consulta
resumo: Detalhes das contas bancárias.
---
## Para que serve {#para_que_serve}

Banco, agência, número, saldo inicial e responsável (`responsavelPessoaId`/`responsavel`: a pessoa que responde pelas transferências da conta no extrato — perna de saída usa o responsável da origem, de entrada o do destino; defina com `gerenciar_conta_bancaria`). É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: ver dados cadastrais.

Não use para:
- Saldo atual → `buscar_saldo_atual`.

## Receitas {#receitas}

### Ativas
```json
{ "apenasAtivas": true }
```
