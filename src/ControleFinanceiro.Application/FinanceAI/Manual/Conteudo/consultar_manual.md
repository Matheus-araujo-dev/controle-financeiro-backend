---
grupo: inicio
resumo: Este manual: índice, manual de cada ferramenta (com seções) e visão geral de conceitos.
---
## Para que serve {#para_que_serve}

Devolve o manual do MCP. Sem argumentos: índice por grupo. Com `ferramenta`: manual completo (quando usar, campos gerados do schema, regras, receitas, erros comuns, sequência). Com `secao`: só um trecho. `ferramenta: "visao_geral"`: conceitos e regras de negócio. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: antes da primeira chamada de uma ferramenta que grava na conversa; quando a ferramenta devolver um erro que você não entendeu; quando houver dúvida entre opções (ex.: `modoDivisao`).

Não use para:
- Executar qualquer ação: o manual só explica.

## Regras de negócio {#regras}

- Manual maior que uma resposta vem com `secoesNaoIncluidas`: peça cada uma com `secao`.
- Seção inexistente devolve a lista de seções válidas.

## Receitas {#receitas}

### Índice
```json
{}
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
