---
grupo: lancamentos
resumo: Registra uma despesa (conta a pagar): à vista, parcelada, no cartão, já paga, dividida ou recorrente.
---
## Para que serve {#para_que_serve}

Registra uma **despesa / gasto / conta a pagar** com as mesmas regras da tela: à vista ou parcelada, no cartão (entra na fatura) ou fora dele, já paga ou em aberto, com desconto/juros/multa, rateio em várias categorias, divisão entre membros da família, recorrência mensal, código de pagamento (Pix/boleto) e conta vinculada. Categoria, forma de pagamento, cartão, conta e responsável são inferidos do cadastro e do histórico do fornecedor quando não informados.

## Quando usar e quando não usar {#quando_usar}

Use para: "gastei 45,90 no mercado", "lança a conta de luz de 230 vencendo dia 10", "comprei uma TV em 10x no Nubank", "a internet de 120 é dividida entre mim e a Ana, todo mês", "registra o boleto do condomínio".

Não use para:
- **Receita / dinheiro que entra** → `criar_recebimento`.
- **Mover dinheiro entre contas da família** (não é despesa) → `criar_transferencia`.
- **Pagar uma conta que já está lançada** → `liquidar_lancamento` (aqui você criaria outra conta).
- **Pagar a fatura do cartão** → `gerenciar_fatura` `acao: "pagar"` (a fatura já soma as compras).
- **Corrigir um lançamento existente** → `alterar_lancamento`. **Copiar** um lançamento → `duplicar_lancamento`.
- **Compras de uma fatura em PDF** → `importar_fatura_cartao` / `iniciar_conciliacao_fatura`.
- Vários lançamentos de uma vez → esta mesma ferramenta com `itens` (lote).

## Regras de negócio {#regras}

- **Envie só o que o usuário disse.** Omitido = inferido (cadastro/histórico) ou perguntado (`status: "incompleto"`). Não preencha campos por conta própria.
- `valor` é o **total** (se parcelado, o total da compra). `desconto`/`juros`/`multa` ≥ 0; o líquido (valor − desconto + juros + multa) precisa ser > 0.
- `descricao` até 200 caracteres (parcelado: o marcador " n/N" de cada parcela conta dentro dos 200 — a prévia usa a mesma regra da gravação); `observacao` até 1000; `numeroDocumento` até 80; `parcelas` de 1 a 120 (mesmos limites da tela e da API).
- **Recebedor**: `recebedor` ou `recebedorNome` (nome livre). Se não existir pessoa com esse nome (sem diferença de maiúsculas, acentos e espaços), vira **pessoa avulsa** (aviso no resumo): não entra nas opções do cadastro e é reaproveitada pelo nome da próxima vez. Nunca cria cadastrada; para cadastro fixo use `gerenciar_pessoa`. Com nomes parecidos a operação pergunta; para confirmar que é novo, `cadastrarRecebedor: true`. Sem recebedor, a descrição é usada para identificá-lo ("Netflix").
- **Recorrência com avulsa**: a avulsa é promovida a cadastrada automaticamente; o resumo e o resultado (`pessoaPromovida`) avisam.
- **Cartão**: forma de cartão exige `cartao` (ou o cartão do histórico). Compra no cartão vai para a fatura pela regra de fechamento; `pago`, `dataPagamento` e `contaBancaria` não valem (é quitada pela fatura). Fatura da data já fechada/paga → pergunta `forcarProximaFatura`.
- **Fora do cartão**: `vencimento` padrão = `data`. `pago: true` (ou `dataPagamento`) cria já liquidado e exige conta bancária (padrão: histórico ou a conta mais usada). `dataPagamento` não pode ser futura nem anterior à `data`.
- **Forma com baixa automática**: o lançamento nasce PAGO (o resumo avisa). Se ainda não foi pago, use outra forma.
- `formaPagamentoBaixa` (ex.: boleto pago via Pix) vira a forma do lançamento: a conta guarda uma forma só. Não pode ser de cartão.
- **Responsável** (`pagador`): um membro da família. Padrão: membro padrão da categoria → histórico → único membro.
- **Divisão** (`divisaoEntrePagadores`): exige `modoDivisao` — ver a seção *Divisão entre pagadores*.
- **Recorrência**: `recorrente: true` cria a regra mensal (o lançamento é a 1ª ocorrência). Não combina com `parcelas` > 1 nem com `modoDivisao: "cada"`.
- **Código de pagamento**: Pix copia e cola, chave Pix ou linha digitável/código de barras; validado e com tipo detectado. Chave Pix vai para todas as parcelas; copia e cola/boleto só para a primeira. `codigosPorCompetencia` só com `recorrente: true`.
- **Conta vinculada**: `contaVinculadaOrigemId` = ID de uma conta a **receber** existente e ainda não vinculada.
- Data futura: emissão hoje e vencimento na data informada (aviso). Vencimento futuro é permitido; só a **data do pagamento** não pode ser futura.
- **Duplicata (aviso, não bloqueio)**: se já existe conta em aberto (pendente, vencida, futura ou parcial) com descrição parecida, mesmo vencimento, mesma pessoa e o mesmo valor que ficaria gravado (o da 1ª parcela no parcelado; a parte de cada pessoa em `modoDivisao: "cada"`, amarrada à pessoa), com a mesma quantidade de parcelas, a prévia lista essas contas e pergunta `criarMesmoAssim`. Só grava com `criarMesmoAssim: true`, depois de o usuário confirmar que não é duplicata. É a mesma regra da tela/API (409 `CONTA_DUPLICADA`) e vale para cada item do lote (`itens`). Um lançamento avulso não é comparado com parcela nem com mês de recorrência; compra no cartão fica fora do aviso, como na tela.

## Divisão entre pagadores {#divisao}

Quando o gasto é de mais de um membro da família, envie `divisaoEntrePagadores` (≥ 2 membros) **e** `modoDivisao`. Não há modo padrão; se faltar, a operação pergunta — e você deve perguntar ao usuário se ele não disse.

**`"unica"` — conta única com cotas.** UMA conta a pagar (com as parcelas) no principal (`pagador` informado, se estiver na divisão, ou o primeiro da lista), com a cota de cada participante. É o caso comum: **um** gasto compartilhado que é **uma cobrança só** — mercado da casa, aluguel, internet, luz, streaming, uma compra no cartão dividida. A conta é baixada uma vez; aceita parcelas, cartão e **recorrência** (as ocorrências copiam as cotas); relatórios por pessoa, resumo da pessoa e dashboard por responsável contam a cota de cada um.

**`"cada"` — uma conta por pessoa.** Cria uma conta a pagar **separada** para cada membro (ligadas num grupo), cada uma com a sua parte de valor/desconto/juros/multa e do rateio. Use **só** quando cada pessoa tem de fato a sua própria conta/cobrança, baixada separadamente (ex.: cada um paga a própria mensalidade). **Não aceita recorrência.** Com conta vinculada, o vínculo fica na conta do primeiro.

Como escolher: existe **um** boleto/fatura/Pix/compra? → `"unica"`. Cada pessoa recebe e paga a sua própria cobrança? → `"cada"`. Na dúvida, pergunte ao usuário.

Partes:
- Só `{pagador}` em todas → divide igualmente (em centavos).
- `{pagador, valor}` em todas → a soma fecha exatamente `valor` (o total, antes de desconto/juros/multa).
- `{pagador, percentual}` em todas → soma 100; a última parte absorve o arredondamento.
- Sem misturar valor e percentual; sem pessoa repetida; só membros ativos.

Divisão ≠ `pagador` ≠ `rateios`: `pagador` é o responsável único; `divisaoEntrePagadores` reparte o gasto entre pessoas; `rateios` reparte entre categorias.

## Receitas {#receitas}

### Despesa simples (o resto é inferido)
```json
{ "descricao": "Mercado", "valor": 45.90 }
```

### Despesa já paga, com forma e conta
```json
{ "descricao": "Farmácia", "valor": 82.40, "recebedor": "Drogasil", "formaPagamento": "Pix", "contaBancaria": "Itaú", "pago": true }
```

### Conta a vencer com boleto
```json
{ "descricao": "Condomínio dezembro", "valor": 780.00, "recebedor": "Condomínio Solar", "formaPagamento": "Boleto", "vencimento": "2026-12-10", "codigoPagamento": "<linha digitável do boleto>" }
```

### Gasto pontual com alguém sem cadastro (vira avulsa)
```json
{ "descricao": "Conserto da bicicleta", "valor": 60.00, "recebedorNome": "Seu Jorge Bicicletas", "formaPagamento": "Pix", "pago": true }
```

### Conta paga via Pix com chave do recebedor
```json
{ "descricao": "Diarista", "valor": 180.00, "recebedor": "Maria Diarista", "formaPagamento": "Pix", "codigoPagamento": "maria@exemplo.com.br" }
```

### Dividida igualmente em conta única entre 3
```json
{ "descricao": "Mercado do mês", "valor": 900.00, "recebedor": "Carrefour", "divisaoEntrePagadores": [ { "pagador": "João" }, { "pagador": "Ana" }, { "pagador": "Pedro" } ], "modoDivisao": "unica" }
```

### Dividida por percentual em conta única
```json
{ "descricao": "Aluguel", "valor": 2500.00, "recebedor": "Imobiliária Centro", "pagador": "João", "divisaoEntrePagadores": [ { "pagador": "João", "percentual": 60 }, { "pagador": "Ana", "percentual": 40 } ], "modoDivisao": "unica" }
```

### Dividida por valor
```json
{ "descricao": "Jantar", "valor": 300.00, "recebedor": "Restaurante Sabor", "divisaoEntrePagadores": [ { "pagador": "João", "valor": 180.00 }, { "pagador": "Ana", "valor": 120.00 } ], "modoDivisao": "unica" }
```

### Recorrência mensal dividida (internet)
```json
{ "descricao": "Internet", "valor": 120.00, "recebedor": "Vivo", "formaPagamento": "Boleto", "vencimento": "2026-12-15", "divisaoEntrePagadores": [ { "pagador": "João" }, { "pagador": "Ana" } ], "modoDivisao": "unica", "recorrente": true }
```

### Cada um com a sua própria conta (sem recorrência)
```json
{ "descricao": "Mensalidade academia", "valor": 240.00, "recebedor": "Academia Fit", "divisaoEntrePagadores": [ { "pagador": "João", "valor": 120.00 }, { "pagador": "Ana", "valor": 120.00 } ], "modoDivisao": "cada" }
```

### Compra no cartão parcelada
```json
{ "descricao": "Geladeira", "valor": 3600.00, "recebedor": "Magazine Luiza", "formaPagamento": "Cartão de crédito", "cartao": "Nubank", "parcelas": 10, "data": "2026-12-14" }
```

### Compra no cartão quando a fatura já fechou
```json
{ "descricao": "Uber", "valor": 32.50, "cartao": "Nubank", "forcarProximaFatura": true }
```

### Assinatura recorrente com dia útil e fim
```json
{ "descricao": "Curso de inglês", "valor": 350.00, "recebedor": "Escola Idiomas", "formaPagamento": "Boleto", "vencimento": "2027-01-05", "recorrente": true, "recorrenciaTipoDia": "diaUtil", "recorrenciaDiaVencimento": 5, "recorrenciaDataFim": "2027-12-01" }
```

### Recorrência com código de pagamento por mês
```json
{ "descricao": "Plano de saúde", "valor": 950.00, "recebedor": "Unimed", "formaPagamento": "Boleto", "vencimento": "2027-01-10", "recorrente": true, "codigoPagamento": "<linha digitável de janeiro>", "codigosPorCompetencia": [ { "competencia": "2027-02", "codigo": "<linha digitável de fevereiro>" } ] }
```

### Rateio em duas categorias, com desconto
```json
{ "descricao": "Compra Atacadão", "valor": 600.00, "desconto": 20.00, "recebedor": "Atacadão", "rateios": [ { "categoria": "Alimentação", "valor": 480.00 }, { "categoria": "Limpeza", "valor": 100.00 } ] }
```

### Boleto pago via Pix com juros, ontem
```json
{ "descricao": "IPVA", "valor": 1200.00, "juros": 12.00, "recebedor": "Detran", "formaPagamento": "Boleto", "formaPagamentoBaixa": "Pix", "contaBancaria": "Itaú", "dataPagamento": "ontem" }
```

### Fornecedor novo confirmado
```json
{ "descricao": "Conserto do portão", "valor": 250.00, "recebedor": "Serralheria Silva", "cadastrarRecebedor": true }
```

### Lote: três despesas de uma vez
```json
{ "itens": [ { "descricao": "Padaria", "valor": 18.50 }, { "descricao": "Estacionamento", "valor": 25.00 }, { "descricao": "Café", "valor": 9.90 } ], "atomico": false }
```

### Confirmação (segunda chamada, mesmos dados + código)
```json
{ "descricao": "Mercado", "valor": 45.90, "confirmacao": "<código devolvido em aguardando_confirmacao>" }
```

## Erros comuns {#erros_comuns}

- **Usar `"cada"` para gasto compartilhado** (mercado, internet, aluguel): cria várias contas onde havia uma cobrança só. Use `"unica"`.
- **`recorrente: true` com `modoDivisao: "cada"`** → pendência em `modoDivisao`. Reenvie com `modoDivisao: "unica"` (ou tire a recorrência se cada pessoa tem mesmo uma cobrança própria).
- **`divisaoEntrePagadores` sem `modoDivisao`** → `incompleto` perguntando o modo: pergunte ao usuário, não escolha sozinho.
- **Soma das partes não fecha** o valor total (ou percentuais ≠ 100) → corrija as partes. Lembre: partes por valor somam o `valor` original, não o líquido; `rateios` somam o líquido.
- **Pessoa da divisão não é membro** (é fornecedor) → só membros da família entram na divisão de despesa.
- **`recorrente` com `parcelas` > 1** → escolha um dos dois.
- **`pago`/`dataPagamento` em compra no cartão** → compra no cartão é quitada pela fatura.
- **Fatura fechada/paga** → `forcarProximaFatura: true` (se o usuário concordar) ou corrija a data.
- **Campo inventado** (`categoriaId`, `pagadorId`, `responsavel`…) → recusado: use os nomes da seção Campos.
- **Confirmar com dados diferentes** do resumo → um novo resumo e um novo código são emitidos; mostre-o de novo.
- **Criar despesa para "paguei a conta X"** quando a conta já existe → use `liquidar_lancamento`.

## Sequência de chamadas {#sequencia}

1. (início da conversa) `carregar_contexto` para conhecer contas, cartões, formas, categorias e membros.
2. `criar_lancamento` só com o que o usuário disse.
3. `status: "incompleto"` → pergunte o que está em `faltando` (ofereça as `opcoes`) e chame de novo com tudo.
4. `status: "aguardando_confirmacao"` → mostre `resumo` e `avisos` (fatura de destino, baixa automática, cadastro novo…) e peça "sim".
5. Com o "sim", repita a chamada com os mesmos dados + `confirmacao`.
6. `status: "concluido"` → informe o resultado; guarde o `operacaoId` (desfazer em até 60 s com `desfazer_operacao`).
