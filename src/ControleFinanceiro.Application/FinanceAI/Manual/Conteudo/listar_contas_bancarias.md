---
grupo: consulta
resumo: Detalhes das contas bancárias.
---
## Para que serve {#para_que_serve}

Banco, agência, número, saldo inicial e responsável (`responsavelPessoaId`/`responsavelNome`: a pessoa que responde pelas transferências da conta no extrato — perna de saída usa o responsável da origem, de entrada o do destino; defina com `gerenciar_conta_bancaria`). É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: ver dados cadastrais.

Não use para:
- Saldo atual → `buscar_saldo_atual`.

## Regras de negócio {#regras}

- Mesma listagem da tela (`ContaBancariaAppService`, `GET /contas-bancarias`): filtros `busca`, `banco`, `agencia`, `numeroConta`, `tiposConta`, `ativo` (ou `apenasAtivas`, padrão true), os mesmos campos de cada conta (limite compartilhado dos cartões, data do saldo inicial, ícone, cor, responsável) e o mesmo `resumo` da lista.

## Receitas {#receitas}

### Ativas
```json
{ "apenasAtivas": true }
```
