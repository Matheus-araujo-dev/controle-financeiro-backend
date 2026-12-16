---
grupo: cadastros
resumo: Cria, atualiza, arquiva, exclui, promove ou mescla pessoas (membros, fornecedores, clientes, avulsas) e chaves Pix.
---
## Para que serve {#para_que_serve}

Cadastro de pessoas: papéis pagador/recebedor (membro da família = os dois), categorias padrão de despesa/receita, contatos e chaves Pix. Também cuida das pessoas avulsas (promover a cadastrada, dispensar a sugestão de promoção) e da junção de cadastros duplicados: mesclar uma pessoa, avulsa ou cadastrada, noutra.

Situações (`status`): **cadastrada** (permanente, aparece nas opções), **avulsa** (nome usado num lançamento ou importação, sem cadastro; fica fora das opções e da lista, mas aparece na busca) e **arquivada** (o antigo "inativa").

## Quando usar e quando não usar {#quando_usar}

Use para: cadastrar um fornecedor fixo, tornar alguém membro (ehPagador + ehRecebedor), cadastrar a chave Pix padrão, promover uma avulsa que virou frequente, juntar uma avulsa duplicada ("Padaria do Zé" e "padaria do ze") numa pessoa já cadastrada, arquivar pessoas sem uso.

Avulsa ou cadastrada:
- Gasto pontual com alguém que não vai se repetir → não cadastre: informe só o nome no lançamento (`recebedorNome`/`pagadorNome`) e ela vira avulsa.
- Fornecedor fixo, com recorrência, chave Pix ou categoria padrão → `criar` (cadastrada) ou `promover` a avulsa existente.

Não use para:
- Membros com login no espaço → tela de Espaços.
- Fornecedor novo num lançamento → `criar_lancamento` registra sozinho como avulsa.
- Achar pessoas sem uso ou avulsas frequentes → `listar_pessoas` com `modo`.

## Regras de negócio {#regras}

- Atualização: campo omitido mantém; null ou "" limpa campo anulável.
- `chavesPix` substitui a lista inteira ([] ou null remove todas).
- Chave Pix padrão: com uma ou mais chaves, exatamente uma é a padrão (`padrao: true`) — é a que aparece para copiar nas contas a pagar dessa pessoa quando a conta não tem código próprio. Com uma única chave ela vira padrão sozinha. Com mais de uma, marque qual é a padrão; sem marcação (ou ao remover a padrão deixando outras) a operação é recusada com "Com mais de uma chave Pix, marque qual é a padrão." — pergunte ao usuário, não escolha por ele. Pessoas antigas com várias chaves e nenhuma padrão só podem ser atualizadas depois de escolher a padrão. A regra é só a do cadastro (a mesma da tela e da API); a prévia da confirmação já a executa, então a recusa aparece antes do código de confirmação.
- Excluir só sem nenhum vínculo; com vínculo, `arquivar` (igual a `inativar`).
- `promover`: avulsa vira cadastrada com o mesmo id; nenhum lançamento se perde. Arquivada não se promove (use `ativar`).
- `mesclar` (junção de cadastro duplicado): `pessoaId` é a origem — **avulsa ou cadastrada** (ex.: "Clin Vet Amigo Bicho" duplicando "Clínica veterinaria Amigo Bicho") — e `destinoPessoaId` quem fica (não arquivada). Move, numa transação, toda referência à origem (inclusive registros na lixeira): contas a pagar/receber (pagador/recebedor, também em **fatura fechada** e **mês fechado** — só a pessoa muda; valor, vencimento, status, fatura e descrição ficam iguais), participações em contas divididas, recorrências e reembolsos recorrentes (modelos JSON), planos, compras planejadas, itens do WhatsApp, membro padrão de categorias, padrões de cartão, responsável de conta bancária, conciliações, memória de estabelecimento e chaves Pix. Conflitos: chave Pix repetida e chave padrão ficam as do destino (a da origem é descartada e listada); categoria padrão da pessoa fica a do destino (vazia herda a da origem); listas da memória de estabelecimento não duplicam. Bloqueia (ajuste antes): as duas pessoas na mesma conta dividida ou na mesma recorrência. Registra "Junção de cadastro duplicado" na auditoria (ids, nomes e contagens) e a origem vai para a lixeira sem nenhuma referência. A primeira chamada devolve em `previa` as quantidades por tipo e os conflitos; mostre ao usuário antes de confirmar.
- Recorrência com uma avulsa promove a avulsa automaticamente (o resumo do lançamento avisa).
- Sugestão de promover: avulsa com 3+ contas em 90 dias. `dispensar_sugestao` guarda a data; ela só volta depois de 90 dias E 3 contas novas.
- Criar aqui gera pessoa cadastrada; lançamentos e importação nunca criam cadastrada.
- Aceita lote (`itens`), por exemplo para arquivar várias pessoas de uma vez.

## Receitas {#receitas}

### Novo membro da família
```json
{ "acao": "criar", "nome": "Ana", "tipoPessoa": "fisica", "ehPagador": true, "ehRecebedor": true }
```

### Fornecedor com categoria padrão
```json
{ "acao": "criar", "nome": "Vivo", "tipoPessoa": "juridica", "ehRecebedor": true, "contaGerencialDespesaId": "Internet" }
```

### Promover uma avulsa
```json
{ "acao": "promover", "pessoaId": "Padaria do Zé" }
```

### Mesclar avulsa numa pessoa cadastrada
```json
{ "acao": "mesclar", "pessoaId": "padaria do ze", "destinoPessoaId": "<ID da pessoa cadastrada>" }
```

### Juntar cadastro duplicado (cadastrada em cadastrada)
```json
{ "acao": "mesclar", "pessoaId": "<ID do cadastro duplicado, que sai>", "destinoPessoaId": "<ID do cadastro que fica>" }
```

### Dispensar a sugestão de promover
```json
{ "acao": "dispensar_sugestao", "pessoaId": "<ID da avulsa>" }
```

### Arquivar
```json
{ "acao": "arquivar", "pessoaId": "<ID da pessoa>" }
```

## Erros comuns {#erros_comuns}

- Excluir pessoa com lançamentos → use `arquivar`.
- Trocar à mão o recebedor/pagador de contas em fatura fechada (é recusado) para unificar um cadastro duplicado → use `mesclar`, que troca só a pessoa.
- Inverter origem e destino: a origem é a que **sai** (vai para a lixeira).
- Confirmar a mesclagem sem mostrar a `previa` ao usuário.
