---
grupo: consulta
resumo: Extrato: movimentações financeiras com filtros e paginação.
---
## Para que serve {#para_que_serve}

Movimentações (entradas/saídas efetivas) por período, conta, tipo, responsável e busca. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "extrato do Itaú", "o que saiu da conta".

Não use para:
- Contas em aberto → `buscar_contas_a_pagar`.
- Alterar uma transferência → `editar_transferencia`.

## Regras de negócio {#regras}

- Filtros da tela: `contaBancariaIds`, `pessoaIds` (contraparte), `responsavelIds`, `statusCodigo`, `natureza`, `ordenarPor`/`direcao`. Cada item traz a origem (`contaPagarId`, `contaReceberId`, `faturaCartaoId`) e a `natureza`.
- **Mesma consulta e totais do extrato da tela** (`MovimentacaoFinanceiraAppService`, `GET /movimentacoes`): canceladas fora, mais recente primeiro. `totalEntradas`/`totalSaidas` **não somam transferências entre contas** (transferência não é receita nem despesa); `porContaBancaria` traz o saldo de cada conta com as transferências.
- Sem `natureza`, traz realizadas e previstas, como o extrato; `natureza: "realizada"` restringe.
- Cada item traz `conta`, `responsavelId`/`responsavel` e `transferenciaId`. Responsável, como no extrato da tela: pagador da conta a pagar, recebedor da conta a receber; em **transferência**, o responsável da conta bancária da perna (saída → conta de origem, entrada → conta de destino). O filtro `responsavelId` usa a mesma regra.
- O filtro `tipo` aceita só `entrada` ou `saida` (como o filtro Tipo do extrato); outro valor é recusado.
- A tela do extrato agrupa por banco e depois por dia; aqui a lista vem plana (mais recente primeiro) com o nome da `conta` em cada item — agrupe por `conta` e `data` para reproduzir a tela.
- `movimentacaoId` devolve o detalhe da tela: em transferência, `transferencia` com conta de origem e destino e a outra perna, mais `podeEditar` (true quando a transferência pode ser editada com `editar_transferencia`: não cancelada, não conciliada e com os meses abertos).

## Receitas {#receitas}

### Do mês
```json
{ "mes": 12, "ano": 2026 }
```

### Extrato de um responsável
```json
{ "mes": 12, "ano": 2026, "responsavelId": "<id da pessoa>" }
```

### Detalhe de uma transferência
```json
{ "movimentacaoId": "<id da movimentação>" }
```
