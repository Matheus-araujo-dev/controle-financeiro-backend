---
grupo: cartao_fatura
resumo: Grava os itens novos de uma fatura importada (após a prévia e a revisão do usuário).
---
## Para que serve {#para_que_serve}

Confirma a importação dos lançamentos novos de uma fatura: cada item é categorizado (memória do estabelecimento, depois IA); por item dá para sobrepor recebedor/pagador/categoria, rateio, recorrência, reembolso e pagadores adicionais (com `modoDivisao`). Como na tela, a memória do estabelecimento é aprendida por padrão (`aprender` omitido = true; envie `aprender: false` para não aprender). Apenas administradores.

## Quando usar e quando não usar {#quando_usar}

Use para: depois de `importar_fatura_cartao` e da confirmação do usuário.

Não use para:
- Prévia → `importar_fatura_cartao`.

## Regras de negócio {#regras}

- Recebedor que não existe (`recebedorNome` no item ou padrão) vira **pessoa avulsa**, reaproveitada pelo nome (sem diferença de maiúsculas/acentos) nos próximos itens e importações. A importação nunca cria pessoa cadastrada; promova depois com `gerenciar_pessoa` se o fornecedor for fixo.
- Pagadores adicionais num item exigem `modoDivisao`: `"unica"` para compra compartilhada (uma cobrança só), `"cada"` só quando cada pessoa tem a própria cobrança — ver `visao_geral`, seção `divisao`.

## Receitas {#receitas}

### Confirmar dois itens, um dividido em conta única
```json
{ "cartaoNome": "Nubank", "dataVencimentoFatura": "2027-01-10", "itens": [ { "dataTransacao": "2026-12-05", "descricao": "IFOOD", "valor": 58.90 }, { "dataTransacao": "2026-12-07", "descricao": "CARREFOUR", "valor": 420.00, "pagadoresAdicionaisNomes": ["Ana"], "modoDivisao": "unica" } ] }
```
