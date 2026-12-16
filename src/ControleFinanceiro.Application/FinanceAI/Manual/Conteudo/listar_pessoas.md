---
grupo: consulta
resumo: Busca pessoas com o cadastro completo (papéis, categorias padrão, chaves Pix, situação) e lista avulsas a promover ou pessoas a arquivar.
---
## Para que serve {#para_que_serve}

Pessoas (membros, fornecedores, clientes) com documento, contatos, papéis pagador/recebedor, categorias padrão, chaves Pix e situação (`status`: cadastrada, avulsa ou arquivada). É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: conferir se alguém é membro (pagador e recebedor) ou fornecedor; ver a chave Pix padrão (a que é copiada nas contas a pagar; com uma ou mais chaves, sempre há exatamente uma padrão — exceto cadastros antigos com várias chaves ainda sem escolha); achar avulsas frequentes (`modo` = sugestoes_promocao) ou pessoas sem uso para arquivar (`modo` = candidatas_arquivamento).

Não use para:
- Lançar → basta o nome na ferramenta de lançamento.

## Regras de negócio {#regras}

- Sem busca, avulsas ficam fora da lista (como nas opções da tela); com `nome`/`busca` elas aparecem marcadas com `avulsa: true`. `incluirAvulsas` ou `status` = avulsa mostram todas.
- Cada pessoa traz, como a lista da tela: `papel` (pagador, recebedor ou ambos), as categorias padrão com id e nome (`contaGerencialDespesaId`/`contaGerencialDespesa`, `contaGerencialReceitaId`/`contaGerencialReceita`) e `chavePixPadrao` (a chave copiada pelo botão "Copiar Pix": a marcada como padrão, ou a única chave; `null` sem chave ou com várias sem padrão), além de `chavesPix` com todas.
- Candidatas a arquivar: sem conta nos últimos 12 meses (nem vencimento futuro), sem recorrência ativa, sem chave Pix e fora da família. Arquive com `gerenciar_pessoa` (`acao` = arquivar, em lote com `itens`).

## Receitas {#receitas}

### Por nome
```json
{ "nome": "Ana" }
```

### Só as avulsas
```json
{ "status": "avulsa" }
```

### Avulsas que valem promover
```json
{ "modo": "sugestoes_promocao" }
```

### Pessoas sem uso para arquivar
```json
{ "modo": "candidatas_arquivamento" }
```
