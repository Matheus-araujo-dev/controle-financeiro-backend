---
grupo: alertas
resumo: Dispensa um alerta do banner da tela inicial, como o botão Dispensar.
---
## Para que serve {#para_que_serve}

Faz o mesmo que o botão **Dispensar** do banner de alertas da tela inicial (`POST /api/v1/alertas/ativos/dispensar`): o alerta some da tela e de `buscar_alertas` para o próprio usuário. Grava, então passa pela confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "dispensa esse alerta", "não quero mais ver o aviso da fatura".

Não use para:
- Desligar um tipo de alerta de vez → `atualizar_configuracao_alertas`.

## Regras de negócio {#regras}

- `tipo` e `chave` obrigatórios, exatamente como vieram em `buscar_alertas`.
- Tipo desconhecido ou chave vazia: erro, como na tela.
- Dispensar de novo o mesmo alerta não faz nada.
- Vale só para o usuário que dispensou e só para o canal tela.

## Receitas {#receitas}

### Dispensar um alerta
```json
{ "tipo": "fatura_vencendo", "chave": "<chave de buscar_alertas>" }
```
