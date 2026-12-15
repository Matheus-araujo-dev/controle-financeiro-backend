---
grupo: cadastros
resumo: Cria ou atualiza cartões de crédito (fechamento, vencimento, padrões da fatura).
---
## Para que serve {#para_que_serve}

Cartões: dias de fechamento e vencimento (definem a fatura das compras), limite, conta de pagamento padrão, padrões da fatura.

## Quando usar e quando não usar {#quando_usar}

Use para: cadastrar cartão novo.

Não use para:
- Pagar fatura → `gerenciar_fatura`.

## Regras de negócio {#regras}

- Mudar dias de fechamento/vencimento afeta o cálculo das próximas faturas.

## Receitas {#receitas}

### Criar
```json
{ "acao": "criar", "nome": "Nubank", "diaFechamentoFatura": 3, "diaVencimentoFatura": 10 }
```
