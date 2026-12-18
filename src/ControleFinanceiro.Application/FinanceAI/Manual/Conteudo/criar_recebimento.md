---
grupo: lancamentos
resumo: Registra uma receita (conta a receber): salário, venda, aluguel recebido, reembolso, já recebida ou a receber.
---
## Para que serve {#para_que_serve}

Registra uma **receita / entrada / conta a receber** com as mesmas regras da tela: já recebida ou a receber, parcelada, com desconto/juros/multa, rateio em várias categorias, divisão entre vários pagadores, recorrência mensal e conta vinculada. Categoria, forma e conta são inferidas do cadastro e do histórico do pagador quando não informadas.

## Quando usar e quando não usar {#quando_usar}

Use para: "recebi o salário de 5.000", "o inquilino paga 1.800 todo dia 5", "vendi a bicicleta por 900 em 3x", "a Ana e o Pedro vão me devolver 300 do jantar".

Não use para:
- **Gasto / dinheiro que sai** → `criar_lancamento`.
- **Transferência entre contas da família** → `criar_transferencia`.
- **Baixar uma receita já lançada** ("o aluguel caiu") → `liquidar_lancamento`.
- **Reembolso ligado a uma despesa existente** (gera as contas a receber a partir dela) → `criar_reembolso`.

## Regras de negócio {#regras}

- Envie só o que o usuário disse; o resto é inferido ou perguntado (`status: "incompleto"`).
- `pagador` (ou `pagadorNome`, nome livre) = quem paga (empresa, cliente, pessoa). Se não existir pessoa com esse nome (sem diferença de maiúsculas, acentos e espaços), vira **pessoa avulsa**, reaproveitada pelo nome depois; nunca cria cadastrada (com nomes parecidos, a operação pergunta; confirme com `cadastrarPagador: true`).
- Recorrência com pagador avulso promove a avulsa a cadastrada automaticamente; o resumo e o resultado (`pessoaPromovida`) avisam.
- `recebedor` = membro da família que recebe.
- `valor` é o total; líquido = valor − desconto + juros + multa (> 0). Até 120 parcelas.
- `recebido: true` (ou `dataRecebimento`) cria já recebido e exige conta bancária. `dataRecebimento` não pode ser futura nem anterior à `data`.
- Forma de cartão de crédito não vale para receita. Forma com baixa automática cria a conta já RECEBIDA (aviso no resumo).
- `formaRecebimentoBaixa` vira a forma do lançamento (uma forma só, como na tela).
- Recorrência mensal com `recorrente: true` (não combina com parcelas nem com `modoDivisao: "cada"`).
- `contaVinculadaOrigemId` = ID de uma conta a **pagar** existente, não vinculada.
- Não há `codigoPagamento` em conta a receber.
- Limites iguais aos da tela/API: `descricao` até 200 (parcelado: o marcador " n/N" de cada parcela conta dentro dos 200, mesma regra na prévia e na gravação), `observacao` até 1000, `numeroDocumento` até 80, `parcelas` de 1 a 120; a **data do recebimento** não pode ser futura (vencimento futuro é permitido).
- **Duplicata (aviso, não bloqueio)**: se já existe conta em aberto (pendente, vencida, futura ou parcial) com descrição parecida, mesmo vencimento, mesma pessoa e o mesmo valor que ficaria gravado (o da 1ª parcela no parcelado; a parte de cada pessoa em `modoDivisao: "cada"`, amarrada à pessoa), com a mesma quantidade de parcelas, a prévia lista essas contas e pergunta `criarMesmoAssim`. Só grava com `criarMesmoAssim: true`, depois de o usuário confirmar que não é duplicata. É a mesma regra da tela/API (409 `CONTA_DUPLICADA`) e vale para cada item do lote (`itens`). Um lançamento avulso não é comparado com parcela nem com mês de recorrência; compra no cartão fica fora do aviso, como na tela.

## Divisão entre pagadores {#divisao}

Quando mais de uma pessoa paga a mesma receita, envie `divisaoEntrePagadores` (≥ 2 pessoas cadastradas, ativas e marcadas como pagador) **e** `modoDivisao` — sem padrão: se faltar, a operação pergunta.

- **`"unica"`**: UMA conta a receber (no `pagador` informado, se estiver na divisão, ou no primeiro) com a cota de cada pagador. Use quando é **um** recebimento só, dividido entre quem paga (ex.: aluguel pago por dois inquilinos numa transferência só). Baixa uma vez; aceita recorrência.
- **`"cada"`**: uma conta a receber separada por pagador. Use só quando cada um paga a sua parte separadamente (cada pagamento é baixado sozinho). **Não aceita recorrência.**

Partes iguais (só `{pagador}`), por `valor` (soma = valor total) ou por `percentual` (soma = 100). Pessoas novas não entram na divisão: cadastre antes (`gerenciar_pessoa`).

## Receitas {#receitas}

### Salário já recebido
```json
{ "descricao": "Salário", "valor": 5000.00, "pagador": "Empresa X", "recebedor": "João", "contaBancaria": "Itaú", "recebido": true }
```

### Aluguel a receber, recorrente todo dia 5
```json
{ "descricao": "Aluguel apartamento", "valor": 1800.00, "pagador": "Carlos Inquilino", "vencimento": "2027-01-05", "recorrente": true }
```

### Venda parcelada
```json
{ "descricao": "Venda bicicleta", "valor": 900.00, "pagador": "Marcos", "parcelas": 3, "formaPagamento": "Pix" }
```

### Recebimento pontual de alguém sem cadastro (vira avulsa)
```json
{ "descricao": "Venda do sofá", "valor": 400.00, "pagadorNome": "Vizinho do 302", "recebido": true }
```

### Devolução dividida em contas separadas
```json
{ "descricao": "Parte do jantar", "valor": 300.00, "divisaoEntrePagadores": [ { "pagador": "Ana" }, { "pagador": "Pedro" } ], "modoDivisao": "cada" }
```

### Um recebimento só, pago por dois (conta única)
```json
{ "descricao": "Aluguel sala comercial", "valor": 3000.00, "divisaoEntrePagadores": [ { "pagador": "Loja A", "percentual": 50 }, { "pagador": "Loja B", "percentual": 50 } ], "modoDivisao": "unica", "recorrente": true }
```

### Recebido ontem por transferência
```json
{ "descricao": "Freela site", "valor": 1500.00, "pagador": "Agência Web", "formaRecebimentoBaixa": "Transferência", "contaBancaria": "Nubank", "dataRecebimento": "ontem" }
```

## Erros comuns {#erros_comuns}

- Usar `criar_recebimento` para "recebi o aluguel" quando o aluguel já está lançado → use `liquidar_lancamento`.
- `recorrente: true` com `modoDivisao: "cada"` → reenvie com `"unica"` ou sem recorrência.
- Pagador novo dentro da divisão → cadastre antes com `gerenciar_pessoa`.
- Forma de cartão de crédito numa receita → informe Pix, transferência, dinheiro…
- `recebido`/`dataRecebimento` sem conta bancária resolvível → informe `contaBancaria`.

## Sequência de chamadas {#sequencia}

1. `carregar_contexto` (se ainda não carregado).
2. `criar_recebimento` com o que o usuário disse → `incompleto` (pergunte) ou `aguardando_confirmacao` (mostre o resumo).
3. Após o "sim", repita com os mesmos dados + `confirmacao`.
4. Guarde o `operacaoId` para `desfazer_operacao` (60 s).
