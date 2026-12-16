---
grupo: cartao_fatura
resumo: Confirma vários itens da revisão de fatura numa operação só, a mesma do botão Confirmar da tela.
---
## Para que serve {#para_que_serve}

Processa de uma vez os itens prontos da revisão (conciliação) de uma fatura: cada item é **vinculado** a um lançamento existente, vira **lançamento novo** ou é **ignorado**. É a mesma operação da tela e da API (`POST /api/v1/faturas/{faturaId}/conciliacoes/{id}/revisao`): o servidor divide os itens em blocos, grava cada item na própria transação e devolve o resultado por item.

## Quando usar e quando não usar {#quando_usar}

Use para: confirmar vários itens da revisão depois de o usuário conferir a lista.

Não use para:
- Um item só com nomes em vez de IDs → `vincular_item_conciliacao`, `criar_item_conciliacao` ou `ignorar_item_conciliacao`.
- Ver os itens e candidatos → `listar_itens_pendentes_conciliacao`.

## Regras de negócio {#regras}

- O corpo de cada item é o mesmo da API: `itemId`, `acao` (`vincular`, `criar`, `ignorar`) e os dados de `vincular` ou `criar` com IDs.
- **Leitura parcial**: se a soma dos itens não fecha com o total do documento, nada é gravado sem `aceitarLeituraParcial=true`. Só envie depois de o usuário aceitar (na tela é o botão "Aceitar leitura parcial"). A regra vale igual para tela, API e MCP.
- Um item com erro não desfaz os outros; o resultado traz `ok` e `erro` por item.
- A primeira chamada roda a operação em simulação (nada é gravado) e devolve a prévia por item; só a chamada confirmada grava.
- Para reembolso de um item, confira antes com `previa_reembolso_item_fatura`.

## Receitas {#receitas}

### Vincular um item e ignorar outro
```json
{ "faturaId": "<ID>", "conciliacaoId": "<ID>", "itens": [
  { "itemId": "<ID>", "acao": "vincular", "vincular": { "contaPagarId": "<ID>", "valorEsperadoSistema": 120.5, "usarValorFatura": true } },
  { "itemId": "<ID>", "acao": "ignorar" }
] }
```

### Aceitando a leitura parcial
```json
{ "faturaId": "<ID>", "conciliacaoId": "<ID>", "aceitarLeituraParcial": true, "itens": [ { "itemId": "<ID>", "acao": "ignorar" } ] }
```
