---
grupo: consulta
resumo: Simula à vista × parcelado com juros.
---
## Para que serve {#para_que_serve}

Parcela, total parcelado, custo dos juros e economia à vista; com `rendaMensal`, o comprometimento da renda. É somente leitura: não grava nada e não pede confirmação.

## Quando usar e quando não usar {#quando_usar}

Use para: "vale a pena parcelar?".

Não use para:
- Registrar a compra → `criar_lancamento`.

## Receitas {#receitas}

### 10x com 1,99%
```json
{ "valor": 3000, "parcelas": 10, "jurosMensalPercent": 1.99 }
```
