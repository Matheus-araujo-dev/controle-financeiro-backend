---
grupo: recorrencia_reembolso
resumo: Reembolso recorrente de despesa recorrente: aplicar a toda a recorrência (backfill) e editar com propagação (Membro e administrador, como na tela).
---
## Para que serve {#para_que_serve}

Reembolso ligado à recorrência de uma despesa (ex.: mensalidade que outra pessoa devolve todo mês).
- `acao: "aplicar_na_recorrencia"`: um reembolso avulso de uma ocorrência passa a valer para toda a recorrência; gera os reembolsos que faltam nas ocorrências seguintes, com o mesmo pagador, recebedor, forma, valor, categoria e dia de vencimento. Idempotente.
- `acao: "editar"`: muda valor, pagador, recebedor, forma, categoria (`contaGerencialId`) ou dia de vencimento a partir de uma conta do reembolso, no escopo escolhido.

## Quando usar e quando não usar {#quando_usar}

Use para: "o reembolso da Nextfit devia ser todo mês"; "a partir de março o reembolso é R$ 280".

Não use para:
- Criar o reembolso → `criar_reembolso` (sobre ocorrência recorrente já cria o recorrente, por padrão).
- Cancelar → `cancelar_reembolso` (no recorrente, cancela os em aberto e mantém os liquidados).

## Regras de negócio {#regras}

- Informe `grupoReembolsoId` ou `lancamentoId` (qualquer conta do reembolso ou a despesa de origem).
- Editar: pergunte ao usuário o escopo — `SoEsta` (só esta ocorrência) ou `EstaEFuturas` (esta e as futuras em aberto, e o modelo, para as ocorrências geradas depois). O resumo de confirmação diz quantos reembolsos mudam e quais meses — é o mesmo da prévia da tela.
- Reembolsos liquidados nunca mudam. Futuros editados individualmente **são sobrescritos** e aparecem no resumo como "editada individualmente, será sobrescrita".
- O valor do reembolso é independente do valor da despesa: mudar um não muda o outro.
- Dia de vencimento novo vale no mesmo mês de cada conta; nos meses curtos vale o último dia (31 → 28/29 em fevereiro).

## Receitas {#receitas}

### Aplicar um reembolso avulso a toda a recorrência
```json
{ "acao": "aplicar_na_recorrencia", "grupoReembolsoId": "<ID do grupo do reembolso>" }
```

### Mudar o valor desta e das próximas
```json
{ "acao": "editar", "contaReceberId": "<ID da conta a receber do reembolso>", "escopo": "EstaEFuturas", "valor": 280.00 }
```

### Mudar o dia só desta ocorrência
```json
{ "acao": "editar", "contaReceberId": "<ID da conta a receber do reembolso>", "escopo": "SoEsta", "diaVencimento": 10 }
```
