---
grupo: inicio
resumo: Índice compacto dos campos das operações guiadas de escrita (schema).
---
## Para que serve {#para_que_serve}

Lista as operações de escrita guiadas (lançar, alterar, cancelar, liquidar, estornar, transferir, fatura, duplicar, cancelar reembolso) com campos, tipos e obrigatoriedade. Com `operacao`, as descrições e valores aceitos de uma. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: ver rapidamente o schema de uma operação guiada.

Não use para:
- Quando usar cada opção, regras, receitas e erros comuns → `consultar_manual` (mais completo, inclui o schema gerado).

## Receitas {#receitas}

### Uma operação
```json
{ "operacao": "criar_lancamento" }
```
