---
grupo: cadastros
resumo: Cria, atualiza, arquiva, exclui, promove ou mescla pessoas (membros, fornecedores, clientes, avulsas) e chaves Pix.
---
## Para que serve {#para_que_serve}

Cadastro de pessoas: papéis pagador/recebedor (membro da família = os dois), categorias padrão de despesa/receita, contatos e chaves Pix. Também cuida das pessoas avulsas: promover a cadastrada, mesclar numa pessoa existente e dispensar a sugestão de promoção.

Situações (`status`): **cadastrada** (permanente, aparece nas opções), **avulsa** (nome usado num lançamento ou importação, sem cadastro; fica fora das opções e da lista, mas aparece na busca) e **arquivada** (o antigo "inativa").

## Quando usar e quando não usar {#quando_usar}

Use para: cadastrar um fornecedor fixo, tornar alguém membro (ehPagador + ehRecebedor), cadastrar a chave Pix padrão, promover uma avulsa que virou frequente, juntar uma avulsa duplicada ("Padaria do Zé" e "padaria do ze") numa pessoa já cadastrada, arquivar pessoas sem uso.

Avulsa ou cadastrada:
- Gasto pontual com alguém que não vai se repetir → não cadastre: informe só o nome no lançamento (`recebedorNome`/`pagadorNome`) e ela vira avulsa.
- Fornecedor fixo, com recorrência, chave Pix ou categoria padrão → `criar` (cadastrada) ou `promover` a avulsa existente.

Não use para:
- Membros com login no espaço → tela de Espaços.
- Fornecedor novo num lançamento → `criar_lancamento` registra sozinho como avulsa.
- Achar pessoas sem uso ou avulsas frequentes → `listar_pessoas` com `modo`.

## Regras de negócio {#regras}

- Atualização: campo omitido mantém; null ou "" limpa campo anulável.
- `chavesPix` substitui a lista inteira ([] ou null remove todas).
- Chave Pix padrão: com uma ou mais chaves, exatamente uma é a padrão (`padrao: true`) — é a que aparece para copiar nas contas a pagar dessa pessoa quando a conta não tem código próprio. Com uma única chave ela vira padrão sozinha. Com mais de uma, marque qual é a padrão; sem marcação (ou ao remover a padrão deixando outras) a operação é recusada com "Com mais de uma chave Pix, marque qual é a padrão." — pergunte ao usuário, não escolha por ele. Pessoas antigas com várias chaves e nenhuma padrão só podem ser atualizadas depois de escolher a padrão.
- Excluir só sem nenhum vínculo; com vínculo, `arquivar` (igual a `inativar`).
- `promover`: avulsa vira cadastrada com o mesmo id; nenhum lançamento se perde. Arquivada não se promove (use `ativar`).
- `mesclar`: `pessoaId` é a avulsa (só avulsa pode ser origem) e `destinoPessoaId` quem fica. Move contas a pagar/receber, participações, recorrências, planos, compras planejadas, padrões de categoria e cartão, conciliações, memória de estabelecimento e chaves Pix; depois a avulsa vai para a lixeira. A primeira chamada devolve em `previa` as quantidades que serão movidas; mostre ao usuário antes de confirmar.
- Recorrência com uma avulsa promove a avulsa automaticamente (o resumo do lançamento avisa).
- Sugestão de promover: avulsa com 3+ contas em 90 dias. `dispensar_sugestao` guarda a data; ela só volta depois de 90 dias E 3 contas novas.
- Criar aqui gera pessoa cadastrada; lançamentos e importação nunca criam cadastrada.
- Aceita lote (`itens`), por exemplo para arquivar várias pessoas de uma vez.

## Receitas {#receitas}

### Novo membro da família
```json
{ "acao": "criar", "nome": "Ana", "tipoPessoa": "fisica", "ehPagador": true, "ehRecebedor": true }
```

### Fornecedor com categoria padrão
```json
{ "acao": "criar", "nome": "Vivo", "tipoPessoa": "juridica", "ehRecebedor": true, "contaGerencialDespesaId": "Internet" }
```

### Promover uma avulsa
```json
{ "acao": "promover", "pessoaId": "Padaria do Zé" }
```

### Mesclar avulsa numa pessoa cadastrada
```json
{ "acao": "mesclar", "pessoaId": "padaria do ze", "destinoPessoaId": "<ID da pessoa cadastrada>" }
```

### Dispensar a sugestão de promover
```json
{ "acao": "dispensar_sugestao", "pessoaId": "<ID da avulsa>" }
```

### Arquivar
```json
{ "acao": "arquivar", "pessoaId": "<ID da pessoa>" }
```

## Erros comuns {#erros_comuns}

- Excluir pessoa com lançamentos → use `arquivar`.
- Mesclar uma pessoa cadastrada → só avulsa pode ser origem; inverta ou promova.
- Confirmar a mesclagem sem mostrar a `previa` ao usuário.
