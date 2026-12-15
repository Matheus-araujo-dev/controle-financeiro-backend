---
grupo: arquivos_anexos
resumo: Anexa, baixa ou exclui anexos de contas, faturas e compras planejadas.
---
## Para que serve {#para_que_serve}

Anexa (PDF, JPG, PNG, WEBP, TXT até 10 MB; no MCP via `arquivoBase64` até ~700 KB), baixa ou exclui anexos.

## Quando usar e quando não usar {#quando_usar}

Use para: guardar comprovantes e boletos.

Não use para:
- Listar → `buscar_anexos`.

## Regras de negócio {#regras}

- Grava com confirmação em duas etapas.

## Receitas {#receitas}

### Anexar
```json
{ "acao": "anexar", "tipoEntidade": "contas-pagar", "entidadeId": "<ID da conta>", "arquivoBase64": "<base64>", "nomeArquivo": "boleto.pdf" }
```

### Baixar
```json
{ "acao": "baixar", "tipoEntidade": "contas-pagar", "entidadeId": "<ID da conta>", "anexoId": "<ID do anexo>" }
```
