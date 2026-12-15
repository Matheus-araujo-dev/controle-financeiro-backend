---
grupo: inicio
resumo: Carrega de uma vez o cadastro essencial: hoje, contas, cartões, formas, categorias, membros e fornecedores frequentes.
---
## Para que serve {#para_que_serve}

Devolve em uma chamada a data de hoje, contas bancárias, cartões (com dias de fechamento/vencimento), formas de pagamento, categorias de despesa e receita que aceitam lançamento, membros da família e fornecedores/pagadores frequentes. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: o início de qualquer conversa que vá lançar, alterar ou consultar por nome; conferir quais nomes existem antes de perguntar ao usuário.

Não use para:
- Detalhes de uma pessoa (documento, chaves Pix) → `listar_pessoas`.
- Árvore completa de categorias → `listar_categorias`.
- Saldo das contas → `buscar_saldo_atual`.

## Regras de negócio {#regras}

- Não recebe campos.
- Nomes devolvidos aqui podem ser usados diretamente nas ferramentas (não precisa de IDs).

## Receitas {#receitas}

### Carregar
```json
{}
```

## Sequência de chamadas {#sequencia}

Primeira chamada da conversa → depois as ferramentas de consulta ou escrita.
