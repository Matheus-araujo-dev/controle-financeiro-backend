---
grupo: lancamentos
resumo: Dá baixa (pagamento/recebimento) numa conta já lançada, total, parcial ou dividida em meios.
---
## Para que serve {#para_que_serve}

Dá baixa numa conta a pagar ou a receber **já lançada** ("paguei a conta de luz", "recebi o aluguel"), com as opções do modal da tela: valor (parcial ou com juros), data, forma, conta bancária, baixa dividida em vários meios/contas, cancelamento do restante e atualização da recorrência.

## Quando usar e quando não usar {#quando_usar}

Use quando o dinheiro de uma conta existente saiu ou entrou.

Não use para:
- Gasto novo que já foi pago → `criar_lancamento` com `pago: true` (não existe conta para baixar).
- Compra no cartão → é quitada pagando a fatura: `gerenciar_fatura` `acao: "pagar"`.
- Desfazer uma baixa → `estornar_lancamento`.

## Regras de negócio {#regras}

- `lancamento` aceita o ID ou a descrição ("conta de luz"); `tipo` (`pagar`/`receber`) restringe a busca. Com mais de um candidato, a operação pergunta.
- `valor` padrão = saldo em aberto. Menor = pagamento parcial (o restante continua em aberto, ou `cancelarRestante: true` cancela o resto e a conta fica liquidada pelo que foi pago). Maior = juros/multa, e o valor da conta é atualizado.
- `atualizarValorConta: true` faz o valor da conta virar o valor baixado (ex.: desconto negociado); só sem baixas parciais anteriores.
- `data` padrão = hoje; não pode ser futura.
- `formaPagamento` padrão = a forma do lançamento. `contaBancaria` padrão = a do lançamento ou a mais usada.
- `meiosPagamento`: cada item `{contaBancaria, valor, formaPagamento?}` gera uma movimentação; a soma precisa fechar exatamente o valor baixado.
- `atualizarRecorrencia: true` (lançamento recorrente) leva o novo valor à regra e às ocorrências futuras em aberto.
- Conta única dividida (`"unica"`) é baixada inteira de uma vez; contas `"cada"` são baixadas uma a uma.

## Receitas {#receitas}

### Baixa total hoje
```json
{ "lancamento": "conta de luz", "tipo": "pagar" }
```

### Baixa com data e conta
```json
{ "lancamento": "<ID da conta>", "data": "2026-12-10", "contaBancaria": "Itaú", "formaPagamento": "Pix" }
```

### Pagamento parcial
```json
{ "lancamento": "<ID da conta>", "valor": 100.00 }
```

### Parcial cancelando o restante
```json
{ "lancamento": "<ID da conta>", "valor": 180.00, "cancelarRestante": true }
```

### Pago com juros e levar o valor para a recorrência
```json
{ "lancamento": "Internet", "valor": 129.90, "atualizarRecorrencia": true }
```

### Baixa dividida em duas contas
```json
{ "lancamento": "<ID da conta>", "meiosPagamento": [ { "contaBancaria": "Itaú", "valor": 300.00, "formaPagamento": "Pix" }, { "contaBancaria": "Nubank", "valor": 200.00 } ] }
```

### Receita recebida
```json
{ "lancamento": "Aluguel apartamento", "tipo": "receber", "contaBancaria": "Nubank" }
```

### Lote: baixar três contas
```json
{ "itens": [ { "lancamento": "<ID 1>" }, { "lancamento": "<ID 2>" }, { "lancamento": "<ID 3>" } ] }
```

## Erros comuns {#erros_comuns}

- Tentar liquidar compra no cartão → pague a fatura.
- Criar uma despesa nova em vez de baixar a existente → procure antes com `buscar_contas_a_pagar`.
- `meiosPagamento` cuja soma não fecha o valor → ajuste os valores.
- Data futura → a baixa é do que já aconteceu.

## Sequência de chamadas {#sequencia}

1. (opcional) `buscar_contas_a_pagar` / `buscar_contas_a_receber` para achar a conta.
2. `liquidar_lancamento` → resumo com saldo, valor e conta.
3. Após o "sim", repita com `confirmacao`.
