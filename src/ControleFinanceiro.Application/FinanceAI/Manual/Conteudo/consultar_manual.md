---
grupo: inicio
resumo: Este manual: índice, manual de cada ferramenta (com seções) e visão geral de conceitos.
---
## Para que serve {#para_que_serve}

Devolve o manual do MCP. Sem argumentos: índice por grupo. Com `ferramenta`: manual completo (quando usar, campos gerados do schema, regras, receitas, erros comuns, sequência). Com `secao`: só um trecho. `ferramenta: "visao_geral"`: conceitos e regras de negócio. `ferramenta: "manual_completo"` com `parte` (1, 2, 3…): o **manual completo do sistema** em partes — o mesmo texto do recurso MCP `manual://completo`. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: ler o manual completo (`manual_completo`, parte por parte) no início da conversa, se o cliente não lê o recurso `manual://completo`; antes da primeira chamada de uma ferramenta que grava na conversa; quando a ferramenta devolver um erro que você não entendeu; quando houver dúvida entre opções (ex.: `modoDivisao`).

Não use para:
- Executar qualquer ação: o manual só explica.

## Regras de negócio {#regras}

- Manual maior que uma resposta vem com `secoesNaoIncluidas`: peça cada uma com `secao`.
- Seção inexistente devolve a lista de seções válidas.
- `manual_completo`: cada resposta traz `parte`, `totalPartes`, `titulos` e `proximaParte`; continue até `proximaParte` vir vazio. Parte fora do intervalo devolve erro no campo `parte`.

## Receitas {#receitas}

### Índice
```json
{}
```

### Manual completo, primeira parte
```json
{ "ferramenta": "manual_completo", "parte": 1 }
```

### Manual de uma ferramenta
```json
{ "ferramenta": "criar_lancamento" }
```

### Só a seção de divisão
```json
{ "ferramenta": "criar_lancamento", "secao": "divisao" }
```

### Conceitos
```json
{ "ferramenta": "visao_geral", "secao": "recorrencia" }
```
