---
grupo: lancamentos
resumo: Altera campos de uma conta a pagar ou a receber existente (só o que muda).
---
## Para que serve {#para_que_serve}

Altera uma conta a pagar ou a receber já lançada, com os campos do formulário da tela: descrição, valor, desconto/juros/multa, vencimento, emissão, data da compra no cartão, documento, recebedor/pagador, forma, cartão, conta bancária, categoria/rateio, observação, código de pagamento, e vincula recorrência automática a um lançamento sem regra.

## Quando usar e quando não usar {#quando_usar}

Use para: "a luz veio 245 e não 230", "muda o vencimento do IPTU para dia 20", "essa compra foi no Inter, não no Nubank", "coloca a categoria Saúde", "tira do cartão, foi no Pix".

Não use para:
- Marcar como pago → `liquidar_lancamento`. Desfazer um pagamento → `estornar_lancamento`.
- Cancelar → `cancelar_lancamento`; apagar → `excluir_lancamento`.
- Mudar o número de parcelas → cancele e lance de novo (regra da tela).
- Pausar/encerrar/excluir recorrência existente → `gerenciar_recorrencia`.
- Alterar vários lançamentos → esta ferramenta com `itens` (lote).

## Regras de negócio {#regras}

- Envie o `id` e **somente os campos que mudam**; o resto é mantido. Ache o ID com `buscar_contas_a_pagar` / `buscar_contas_a_receber`.
- Bloqueado para conta **liquidada**, **cancelada**, com **pagamento parcial** ou compra em **fatura fechada/paga** — exceto vincular recorrência (`recorrente: true`) a um lançamento liquidado sem regra. Para alterar um lançamento pago, estorne antes.
- Líquido (valor − desconto + juros + multa) precisa continuar > 0. `desconto`/`juros`/`multa` 0 limpa.
- `categoria` substitui o rateio por 100% nela; `rateios` substitui o rateio inteiro (itens `{categoria, valor}` somando o líquido); não envie os dois. Sem mexer no rateio, mudar o valor redistribui o rateio na mesma proporção.
- Cartão: `cartao` exige forma de cartão; `removerCartao: true` exige uma forma que não seja cartão; compra no cartão não tem conta bancária (`removerContaBancaria: true` limpa) e o vencimento é o da fatura — para mudar de fatura, altere `dataCompra` ou o cartão.
- `dataCompra` só vale para conta a pagar no cartão.
- `numeroDocumento` e `observacao`: `"-"` limpa. `codigoPagamento`: `""` remove (só conta a pagar).
- Parcelado: `atualizarParcelasFuturas: true` aplica às parcelas seguintes em aberto (na 1ª parcela isso sempre acontece).
- `propagarParaVinculada: true` leva descrição, vencimento e valores à conta vinculada (reembolso) na mesma transação.
- Recorrência: `recorrente: true` (+ dia/tipo/data fim) cria a regra para um lançamento que ainda não tem; se já tem, use `gerenciar_recorrencia`.

## Receitas {#receitas}

### Achar o lançamento antes
```json buscar_contas_a_pagar
{ "busca": "conta de luz", "mes": 12, "ano": 2026 }
```

### Alterar valor
```json
{ "id": "<ID da conta>", "valor": 245.00 }
```

### Mudar vencimento e aplicar às próximas parcelas
```json
{ "id": "<ID da conta>", "dataVencimento": "2026-12-20", "atualizarParcelasFuturas": true }
```

### Trocar de cartão
```json
{ "id": "<ID da compra>", "formaPagamento": "Cartão de crédito", "cartao": "Inter" }
```

### Tirar do cartão (foi no Pix)
```json
{ "id": "<ID da compra>", "removerCartao": true, "formaPagamento": "Pix", "contaBancaria": "Itaú" }
```

### Novo rateio
```json
{ "id": "<ID da conta>", "rateios": [ { "categoria": "Alimentação", "valor": 150.00 }, { "categoria": "Higiene", "valor": 50.00 } ] }
```

### Vincular recorrência mensal
```json
{ "id": "<ID da conta>", "recorrente": true, "recorrenciaDiaVencimento": 10 }
```

### Remover o código de pagamento
```json
{ "id": "<ID da conta>", "tipo": "pagar", "codigoPagamento": "" }
```

### Lote: corrigir dois valores
```json
{ "itens": [ { "id": "<ID 1>", "valor": 99.90 }, { "id": "<ID 2>", "valor": 59.90 } ], "atomico": true }
```

## Erros comuns {#erros_comuns}

- Reenviar todos os campos do lançamento: envie só o que muda.
- Alterar conta liquidada → `estornar_lancamento` antes (e baixe de novo depois, se for o caso).
- `parcelas` diferente do atual → não é permitido; cancele e lance de novo.
- `categoria` e `rateios` juntos → escolha um.
- `dataVencimento` em compra no cartão → altere `dataCompra` ou o cartão.
- `recorrente: true` num lançamento que já tem regra → `gerenciar_recorrencia`.

## Sequência de chamadas {#sequencia}

1. `buscar_contas_a_pagar` / `buscar_contas_a_receber` (ou `buscar_detalhe`) para obter o `id`.
2. `alterar_lancamento` com `id` + campos que mudam → `aguardando_confirmacao` com o "antes → depois".
3. Após o "sim", repita com `confirmacao`.
