---
grupo: cadastros
resumo: Cria ou atualiza formas de pagamento (só administrador).
---
## Para que serve {#para_que_serve}

Formas de pagamento, incluindo se é de cartão (definido pelo servidor a partir do `tipo`: `credito` é sempre cartão e vai para a fatura; os demais tipos não; não há campo `ehCartao`) e se tem baixa automática (`baixarAutomaticamente`: lançamentos nascem pagos).

## Quando usar e quando não usar {#quando_usar}

Use para: cadastrar Pix, débito…

Não use para:
- Lançar → `criar_lancamento`.

## Regras de negócio {#regras}

- Com baixa automática, todo lançamento com a forma já nasce pago.

## Receitas {#receitas}

### Criar Pix
```json
{ "acao": "criar", "nome": "Pix", "tipo": "pix", "baixarAutomaticamente": false }
```
