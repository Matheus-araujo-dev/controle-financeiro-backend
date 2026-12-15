---
grupo: cadastros
resumo: Cria, atualiza, ativa, inativa ou exclui pessoas (membros, fornecedores, clientes) e chaves Pix.
---
## Para que serve {#para_que_serve}

Cadastro de pessoas: papéis pagador/recebedor (membro da família = os dois), categorias padrão de despesa/receita, contatos e chaves Pix.

## Quando usar e quando não usar {#quando_usar}

Use para: cadastrar um fornecedor antes de lançar, tornar alguém membro (ehPagador + ehRecebedor), cadastrar a chave Pix padrão.

Não use para:
- Membros com login no espaço → tela de Espaços.
- Fornecedor novo num lançamento → `criar_lancamento` cadastra sozinho (com `cadastrarRecebedor`).

## Regras de negócio {#regras}

- Atualização: campo omitido mantém; null ou "" limpa campo anulável.
- `chavesPix` substitui a lista inteira ([] ou null remove todas).
- Excluir só sem nenhum vínculo; com vínculo, `inativar`.
- Aceita lote (`itens`).

## Receitas {#receitas}

### Novo membro da família
```json
{ "acao": "criar", "nome": "Ana", "tipoPessoa": "fisica", "ehPagador": true, "ehRecebedor": true }
```

### Fornecedor com categoria padrão
```json
{ "acao": "criar", "nome": "Vivo", "tipoPessoa": "juridica", "ehRecebedor": true, "contaGerencialDespesaId": "Internet" }
```

### Inativar
```json
{ "acao": "inativar", "pessoaId": "<ID da pessoa>" }
```

## Erros comuns {#erros_comuns}

- Excluir pessoa com lançamentos → use `inativar`.
