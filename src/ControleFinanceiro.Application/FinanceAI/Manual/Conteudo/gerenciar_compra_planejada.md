---
grupo: planejamento
resumo: Gerencia compras planejadas; "realizar" gera o lançamento de verdade.
---
## Para que serve {#para_que_serve}

Lista, cria, atualiza, realiza (gera a conta a pagar com dados reais), marca como comprada (só status), cancela ou reverte.

## Quando usar e quando não usar {#quando_usar}

Use para: planejar compras futuras.

Não use para:
- Lançar gasto direto → `criar_lancamento`.

## Regras de negócio {#regras}

- `realizar` gera lançamento; `comprar` só muda o status.

## Receitas {#receitas}

### Criar
```json
{ "acao": "criar", "titulo": "Notebook", "valorEstimado": 5000, "prioridade": "media" }
```
