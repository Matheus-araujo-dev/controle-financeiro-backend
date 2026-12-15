---
grupo: alertas
resumo: Alertas vigentes hoje para o usuário, segundo a configuração de alertas dele.
---
## Para que serve {#para_que_serve}

Lista o que está "acendendo" hoje para quem pergunta: contas a pagar/receber vencendo, faturas fechando/vencendo, ocorrências de recorrências marcadas com "avisar", contas vencidas e categorias perto ou acima do limite. Respeita a configuração do próprio usuário (tipos ativos e antecedências), em qualquer canal. Somente leitura: não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "tenho algum alerta hoje?", "o que eu preciso ver hoje?".

Não use para:
- Ver ou mudar como os alertas estão configurados → `buscar_configuracao_alertas` / `atualizar_configuracao_alertas`.
- Calendário completo do mês ou pendências detalhadas → `buscar_agenda`.

## Regras de negócio {#regras}

- Cada usuário tem a própria configuração: dois membros do mesmo espaço podem ver listas diferentes.
- Tipos desativados não aparecem, mesmo que haja contas no período.
- A antecedência vale por tipo (ex.: `[0,1]` = hoje e amanhã).

## Receitas {#receitas}

### Alertas de hoje
```json
{}
```
