---
grupo: alertas
resumo: Altera a configuração de alertas do usuário e a marca "avisar" de recorrências.
---
## Para que serve {#para_que_serve}

Muda a configuração de alertas de quem pede: horários de envio, fuso, e-mail de destino, e por tipo se está ativo, os canais e as antecedências. Também marca ou desmarca "avisar" em recorrências importantes (ex.: DAS, honorários). É escrita: passa pela confirmação com código.

## Quando usar e quando não usar {#quando_usar}

Use para: "me avise das faturas por e-mail", "quero alertas às 7h e às 18h", "me lembre do DAS".

Não use para:
- Só consultar → `buscar_configuracao_alertas`.
- Mudar a recorrência em si (valor, dia, pausar) → `gerenciar_recorrencia`.

## Regras de negócio {#regras}

- Parcial: só o que for informado muda. Em `tipos`, cada item só altera os campos enviados daquele tipo.
- `tipo` precisa ser um código válido (`ContaPagarVencendo`, `ContaReceberVencendo`, `FaturaFechando`, `FaturaVencendo`, `RecorrenciaImportante`, `ContasVencidas`, `LimiteCategoria`); código desconhecido devolve erro com as opções.
- `horariosEnvio` substitui a lista inteira; use HH:mm no fuso informado (`fusoHorario`, IANA; padrão America/Sao_Paulo).
- `antecedenciasDias`: até 10 valores, de 0 a 60 dias.
- `recorrenciaId` vem de `listar_recorrencias`. Recorrência marcada com `avisar` alimenta o tipo `RecorrenciaImportante`.

## Receitas {#receitas}

### Alertas às 7h e às 18h
```json
{ "horariosEnvio": ["07:00", "18:00"] }
```

### Faturas vencendo por e-mail, hoje e amanhã
```json
{ "tipos": [{ "tipo": "FaturaVencendo", "ativo": true, "email": true, "antecedenciasDias": [0, 1] }] }
```

### Avisar de uma recorrência
```json
{ "recorrencias": [{ "recorrenciaId": "00000000-0000-0000-0000-000000000000", "avisar": true }] }
```
