---
grupo: arquivos_anexos
resumo: Gera um PDF a partir de texto.
---
## Para que serve {#para_que_serve}

Gera um documento PDF (título, subtítulo, conteúdo). Não grava nada no financeiro; o arquivo volta como link (resource_link no MCP).

## Quando usar e quando não usar {#quando_usar}

Use para: o usuário pediu um arquivo.

Não use para:
- Buscar os dados: consulte antes (`gerar_relatorio`, `buscar_*`) e passe os números prontos.

## Receitas {#receitas}

### Exemplo
```json
{ "titulo": "Resumo de dezembro", "conteudo": "Despesas: R$ 5.200..." }
```
