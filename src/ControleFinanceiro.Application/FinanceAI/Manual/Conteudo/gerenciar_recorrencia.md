---
grupo: recorrencia_reembolso
resumo: Pausa, retoma, encerra, exclui regras de recorrência, gera ocorrências, configura horizonte e códigos por mês.
---
## Para que serve {#para_que_serve}

Ações sobre regras de recorrência já existentes: `pausar`, `retomar`, `encerrar` (com `dataFim`), `excluir` (regra e ocorrências futuras em aberto para a lixeira; as pagas ficam), `gerar_ocorrencias` (até `ateData`), `configurar_horizonte` (meses à frente ou gerar todas) e `definir_codigos_pagamento` (Pix/boleto por competência). Membro e administrador usam todas as ações, como na tela; só `configurar_horizonte` é do administrador: para Membro a resposta é `PERMISSAO` com a mesma mensagem do 403 da tela/API (`PUT /api/v1/recorrencias/configuracao`), já na prévia, e o horizonte não muda.

## Quando usar e quando não usar {#quando_usar}

Use para "pausa a academia", "a assinatura acaba em março", "gera as contas do ano que vem", "o boleto de fevereiro do plano é este".

Não use para:
- Criar recorrência → `criar_lancamento`/`criar_recebimento` com `recorrente: true` (ou `alterar_lancamento` num lançamento sem regra).
- Mudar o valor de uma ocorrência → `alterar_lancamento`; para levar o novo valor às próximas, `liquidar_lancamento` com `atualizarRecorrencia: true`.
- Consultar → `listar_recorrencias` (mostra também o horizonte).

## Regras de negócio {#regras}

- `recorrenciaId` obrigatório para pausar/retomar/encerrar/excluir/definir_codigos_pagamento; em `gerar_ocorrencias`, sem ele gera de todas as regras até o horizonte da família.
- `encerrar`: `dataFim` opcional (omitido = hoje); ocorrências não liquidadas depois dela são canceladas.
- `gerar_ocorrencias` com regra: `ateData` obrigatório (teto de 24 meses, ou o teto do "gerar todas").
- `configurar_horizonte`: `mesesAFrente` 1 a 24 (padrão 6) ou `gerarTodas: true` (até a data fim de cada regra, teto de 60 meses). Aumentar gera as ocorrências que faltam.
- `definir_codigos_pagamento`: `codigosPorCompetencia` `[{competencia: "aaaa-mm", codigo}]`; a ocorrência em aberto já gerada do mês recebe o código e as próximas nascem com ele; código vazio remove. Só recorrência a pagar.
- Excluir manda para a lixeira (30 dias).

## Receitas {#receitas}

### Pausar
```json
{ "acao": "pausar", "recorrenciaId": "<ID da regra>" }
```

### Encerrar com última cobrança
```json
{ "acao": "encerrar", "recorrenciaId": "<ID da regra>", "dataFim": "2027-03-31" }
```

### Gerar ocorrências até uma data
```json
{ "acao": "gerar_ocorrencias", "recorrenciaId": "<ID da regra>", "ateData": "2027-12-31" }
```

### Horizonte de 12 meses
```json
{ "acao": "configurar_horizonte", "mesesAFrente": 12 }
```

### Código do boleto de cada mês
```json
{ "acao": "definir_codigos_pagamento", "recorrenciaId": "<ID da regra>", "codigosPorCompetencia": [ { "competencia": "2027-02", "codigo": "<linha digitável>" }, { "competencia": "2027-03", "codigo": "" } ] }
```

### Lote: pausar duas regras
```json
{ "itens": [ { "acao": "pausar", "recorrenciaId": "<ID 1>" }, { "acao": "pausar", "recorrenciaId": "<ID 2>" } ] }
```

## Erros comuns {#erros_comuns}

- Tentar criar recorrência aqui → use `criar_lancamento` com `recorrente: true`.
- `gerar_ocorrencias` além do teto → reduza `ateData` ou configure o horizonte.

## Sequência de chamadas {#sequencia}

`listar_recorrencias` (pegar o ID) → `gerenciar_recorrencia` → "sim" → `confirmacao`.
