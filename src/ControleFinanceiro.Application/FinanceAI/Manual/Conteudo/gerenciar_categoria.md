---
grupo: cadastros
resumo: Cria, atualiza ou exclui categorias (contas gerenciais).
---
## Para que serve {#para_que_serve}

Categorias de despesa/receita, hierarquia (conta pai), membro padrão (vira o responsável padrão nos lançamentos da categoria).

## Quando usar e quando não usar {#quando_usar}

Use para: criar categoria nova, mudar membro padrão.

Não use para:
- Ver a árvore → `listar_categorias`.

## Regras de negócio {#regras}

- Só administrador ou chave de API de escrita.
- Excluir só sem vínculo; com vínculo, `atualizar` com `ativo: false`.
- Aceita lote.

## Receitas {#receitas}

### Criar
```json
{ "acao": "criar", "descricao": "Pets", "tipo": "despesa" }
```
