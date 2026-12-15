---
grupo: lancamentos
resumo: Cria uma cópia de um lançamento existente (como o botão Duplicar da tela).
---
## Para que serve {#para_que_serve}

Cria um lançamento novo com os mesmos dados do original (valor, contraparte, forma, cartão/conta, rateios, observação), em aberto, **sem** recorrência nem vínculo de reembolso. Datas, descrição e parcelas da cópia podem ser trocadas.

## Quando usar e quando não usar {#quando_usar}

Use para "repete aquela compra", "lança de novo a conta do mês passado".

Não use para:
- Conta que se repete todo mês → `criar_lancamento` com `recorrente: true` ou `alterar_lancamento` com `recorrente: true`.
- Lançamento com dados diferentes em quase tudo → `criar_lancamento`.

## Regras de negócio {#regras}

- Sem `descricao`/`dataEmissao`/`dataVencimento`, valem as do original (descrição sem o marcador de parcela).
- `quantidadeParcelas` padrão 1, com o valor da parcela original; maior que 1 repete esse valor de parcela.

## Receitas {#receitas}

### Duplicar com novo vencimento
```json
{ "id": "<ID da conta>", "dataVencimento": "2027-01-10" }
```

### Duplicar com outra descrição
```json
{ "id": "<ID da conta>", "descricao": "Feira semana 2", "dataEmissao": "hoje" }
```

## Erros comuns {#erros_comuns}

- Esperar que a cópia herde recorrência ou reembolso → não herda.

## Sequência de chamadas {#sequencia}

`buscar_contas_a_pagar` → `duplicar_lancamento` → "sim" → `confirmacao`.
