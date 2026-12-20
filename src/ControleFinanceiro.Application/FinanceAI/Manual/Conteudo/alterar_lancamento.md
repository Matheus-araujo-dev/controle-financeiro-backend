---
grupo: lancamentos
resumo: Altera campos de uma conta a pagar ou a receber existente (só o que muda).
---
## Para que serve {#para_que_serve}

Altera uma conta a pagar ou a receber já lançada, com os campos do formulário da tela: descrição, valor, desconto/juros/multa, vencimento, emissão, data da compra no cartão, documento, recebedor/pagador, forma, cartão, conta bancária, categoria/rateio, observação, código de pagamento, e vincula recorrência automática a um lançamento sem regra.

## Quando usar e quando não usar {#quando_usar}

Use para: "a luz veio 245 e não 230", "divide essa conta com a Ana", "muda o vencimento do IPTU para dia 20", "essa compra foi no Inter, não no Nubank", "coloca a categoria Saúde", "tira do cartão, foi no Pix".

Não use para:
- Marcar como pago → `liquidar_lancamento`. Desfazer um pagamento → `estornar_lancamento`.
- Cancelar → `cancelar_lancamento`; apagar → `excluir_lancamento`.
- Mudar o número de parcelas → cancele e lance de novo (regra da tela).
- Pausar/encerrar/excluir recorrência existente → `gerenciar_recorrencia`.
- Alterar vários lançamentos → esta ferramenta com `itens` (lote).

## Regras de negócio {#regras}

- Envie o `id` e **somente os campos que mudam**; o resto é mantido. Ache o ID com `buscar_contas_a_pagar` / `buscar_contas_a_receber`.
- Bloqueado para conta **liquidada**, **cancelada**, com **pagamento parcial** ou compra em **fatura fechada/paga** — exceto (a) corrigir **só a categoria** (envie apenas `categoria` ou `rateios`) e (b) vincular recorrência (`recorrente: true`) a um lançamento liquidado sem regra. Para alterar outro campo de um lançamento pago, estorne antes.
- **Só categoria/rateio** vale também para conta liquidada, com pagamento parcial, item de fatura fechada/paga e mês fechado, sem estorno: a categoria é classificação e não muda valor, saldo, status, vencimento, fatura, pessoas nem descrição. O rateio continua tendo de fechar o valor líquido, e a troca fica na auditoria. Qualquer outro campo junto volta para a edição comum, com as travas acima.
- Líquido (valor − desconto + juros + multa) precisa continuar > 0. `desconto`/`juros`/`multa` 0 limpa.
- `categoria` substitui o rateio por 100% nela; `rateios` substitui o rateio inteiro (itens `{categoria, valor}` somando o líquido); não envie os dois. Sem mexer no rateio, mudar o valor redistribui o rateio na mesma proporção.
- Cartão: `cartao` exige forma de cartão; `removerCartao: true` exige uma forma que não seja cartão; compra no cartão não tem conta bancária (`removerContaBancaria: true` limpa) e o vencimento é o da fatura — para mudar de fatura, altere `dataCompra` ou o cartão.
- `dataCompra` só vale para conta a pagar no cartão. Se a fatura de destino já estiver paga ou fechada, a resposta volta `FATURA_INDISPONIVEL` com a pergunta da tela: repita com `forcarProximaFatura: true` para lançar na próxima fatura em aberto.
- Limites iguais aos da tela/API (mesma regra do serviço compartilhado): `descricao` até 200 — numa parcela, o marcador " n/N" conta uma vez só, e uma descrição que não mudou não é reavaliada —, `observacao` até 1000, `numeroDocumento` até 80; `desconto`/`juros`/`multa` não podem ser negativos. A quantidade de parcelas da conta é mantida mesmo acima de 120 (contas antigas continuam editáveis); o teto de 120 é só na criação. A data de pagamento/recebimento não pode ser futura.
- `numeroDocumento` e `observacao`: `"-"` limpa. `codigoPagamento`: `""` remove (só conta a pagar).
- Conta a pagar da fatura do cartão (`contaPagarFaturaId` de `buscar_faturas_cartao`): só `codigoPagamento` pode ser alterado aqui; ele é gravado na fatura (mesmo serviço da tela e de `gerenciar_fatura`) e espelhado na conta. Outros campos → altere pela fatura. Vale para Administrador e Membro (como `gerenciar_fatura` ação `codigo_pagamento`); remover quando não há código conclui sem mudança.
- Parcelado: `atualizarParcelasFuturas: true` aplica às parcelas seguintes em aberto (na 1ª parcela isso sempre acontece).
- `propagarParaVinculada: true` leva descrição, vencimento e valores à conta vinculada (reembolso) na mesma transação.
- Recorrência: `recorrente: true` (+ dia/tipo/data fim) cria a regra para um lançamento que ainda não tem; se já tem, use `gerenciar_recorrencia`. A recorrência exige membro responsável (pagador na conta a pagar, recebedor na conta a receber).

## Ocorrência de recorrência: escopo {#escopo_recorrencia}

- Igual à tela ("apenas esta ou esta e todas as futuras?"): editar uma ocorrência de recorrência exige `escopoRecorrencia`. Sem ele a resposta volta `incompleto` pedindo o escopo — pergunte ao usuário.
- `SoEsta`: muda só esta ocorrência; as futuras e o modelo da recorrência ficam como estão.
- `EstaEFuturas`: muda esta e as futuras em aberto **e o modelo da recorrência** (valor, pagador/divisão, categoria, forma de pagamento, dia). As próximas ocorrências geradas pelo horizonte já nascem com os valores novos. Vale para conta a pagar e a receber.
- O resumo da confirmação traz o alcance calculado no backend (o mesmo de `GET /contas-pagar|contas-receber/{id}/alterar-futuras/previa`): quantas contas mudam, de quais meses, quantas liquidadas ficam intocadas e quais futuras editadas à mão serão sobrescritas (aviso).
- Não corrija uma recorrência editando as ocorrências futuras em lote: o modelo ficaria com o valor antigo e as próximas ocorrências nasceriam erradas de novo.

## Divisão da conta única {#divisao}

- `divisaoEntrePagadores` **substitui** a divisão da conta (2 ou mais participantes, incluindo/removendo pessoas). Num lançamento sem divisão, ele passa a ser uma **conta única com cotas** (o equivalente a `modoDivisao: "unica"` da criação). Não existe "cada" na alteração: para contas separadas por pessoa, lance cada uma.
- Partes: só `{pagador}` em todas divide igualmente; com `valor` em todas, a soma fecha o **valor líquido** (o novo, se valor/desconto/juros/multa também mudarem) — diferente da criação, em que as partes por valor somam o valor original; com `percentual`, soma 100.
- O principal (dono da conta) continua o atual se estiver na lista; senão vira o `pagador` informado (se estiver na lista) ou o primeiro.
- `removerDivisao: true` desfaz a divisão: a conta volta a ser 100% do principal. Não combine com `divisaoEntrePagadores`.
- Conta recorrente ou parcelada: a nova divisão (ou a remoção) vale também para as ocorrências/parcelas futuras em aberto (aviso no resumo).
- Sem mexer na divisão, mudar o valor faz as cotas atuais acompanharem o novo líquido na mesma proporção.
- Divisão ≠ rateio: a divisão diz de quem é o gasto; `categoria`/`rateios` dizem em que categoria.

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

### Dividir a conta igualmente entre dois (vira conta única)
```json
{ "id": "<ID da conta>", "divisaoEntrePagadores": [ { "pagador": "João" }, { "pagador": "Ana" } ] }
```

### Mudar as cotas para 70/30
```json
{ "id": "<ID da conta>", "divisaoEntrePagadores": [ { "pagador": "João", "percentual": 70 }, { "pagador": "Ana", "percentual": 30 } ] }
```

### Desfazer a divisão
```json
{ "id": "<ID da conta>", "removerDivisao": true }
```

### Remover o código de pagamento
```json
{ "id": "<ID da conta>", "tipo": "pagar", "codigoPagamento": "" }
```

### Corrigir valor e responsável desta e das próximas ocorrências (e do modelo)
```json
{ "id": "<ID da ocorrência de janeiro>", "valor": 869.22, "pagador": "Ana", "escopoRecorrencia": "EstaEFuturas" }
```

### Lote: corrigir dois valores
```json
{ "itens": [ { "id": "<ID 1>", "valor": 99.90 }, { "id": "<ID 2>", "valor": 59.90 } ], "atomico": true }
```

## Erros comuns {#erros_comuns}

- Reenviar todos os campos do lançamento: envie só o que muda.
- Alterar conta liquidada → `estornar_lancamento` antes (e baixe de novo depois, se for o caso). Só a categoria não precisa: envie apenas `categoria`/`rateios`.
- `parcelas` diferente do atual → não é permitido; cancele e lance de novo.
- `categoria` e `rateios` juntos → escolha um.
- `divisaoEntrePagadores` e `removerDivisao` juntos → escolha um.
- Partes por valor somando o valor original quando há desconto/juros/multa → na alteração somam o valor líquido.
- Mandar `modoDivisao` na alteração → campo não existe aqui; a divisão na alteração é sempre da conta única.
- `dataVencimento` em compra no cartão → altere `dataCompra` ou o cartão.
- `recorrente: true` num lançamento que já tem regra → `gerenciar_recorrencia`.
- Ocorrência de recorrência sem `escopoRecorrencia` → pergunte "só esta" (`SoEsta`) ou "esta e as futuras" (`EstaEFuturas`).
- Editar as futuras uma a uma para corrigir uma recorrência → use uma única alteração com `EstaEFuturas`.

## Sequência de chamadas {#sequencia}

1. `buscar_contas_a_pagar` / `buscar_contas_a_receber` (ou `buscar_detalhe`) para obter o `id`.
2. `alterar_lancamento` com `id` + campos que mudam → `aguardando_confirmacao` com o "antes → depois".
3. Após o "sim", repita com `confirmacao`.
