---
grupo: recorrencia_reembolso
resumo: Gera contas a receber de reembolso a partir de uma conta a pagar (Membro e administrador, como na tela).
---
## Para que serve {#para_que_serve}

A partir de uma despesa existente, gera contas a receber para quem vai reembolsar; `parcelarIgual: true` usa as datas das parcelas originais.

## Quando usar e quando não usar {#quando_usar}

Use para: "a Ana vai me devolver metade do mercado".

Não use para:
- A partir de conta a receber → `criar_reembolso_conta_receber`.
- Dividir um gasto entre membros no próprio lançamento → `divisaoEntrePagadores` em `criar_lancamento`.

## Regras de negócio {#regras}

- `recebedorId` é o membro que recebe o reembolso (nome ou ID). Sem informar, herda o pagador/responsável da conta de origem; o resumo de confirmação mostra quem recebe.
- Quem reembolsa não pode ser o recebedor: o `recebedorId` informado não pode estar em `pagadoresIds`.
- Com `parcelarIgual: true`, `valorTotal` é o total da série a partir da parcela escolhida e é dividido igualmente entre as parcelas: para reembolsar cada parcela de R$ 80,37 em 4 parcelas, envie 321,48 (cada conta a receber fica com 80,37, vinculada à sua parcela de origem).
- Com `parcelarIgual: true` numa compra no cartão, cada parcela do reembolso vence na data de vencimento da fatura da sua parcela de origem.
- Com `parcelarIgual: true` numa compra parcelada, a parcela do mês atual nasce *Pendente* e as dos meses seguintes nascem *Futuro*, virando *Pendente* quando o mês chega (como a recorrência). Reembolso de parcela única fica *Pendente* mesmo vencendo no mês seguinte.
- **Despesa recorrente**: pergunte "só esta ocorrência" ou "toda a recorrência" (padrão: toda). Com toda a recorrência (`aplicarNaRecorrencia` omitido ou `true`) o reembolso vira recorrente: cada ocorrência, já gerada ou futura, ganha o seu, com o mesmo pagador, recebedor, forma, categoria e valor (independente do valor da despesa). Vencimento: o dia do primeiro reembolso, no mês da ocorrência (último dia nos meses curtos); mês atual *Pendente*, seguintes *Futuro*. O resumo mostra quantos reembolsos, o período e Pendente/Futuro. `aplicarNaRecorrencia: false` reembolsa só esta.
- Editar ou aplicar depois à recorrência → `gerenciar_reembolso_recorrente`.
- Cancelar depois → `cancelar_reembolso`.

## Receitas {#receitas}

### Reembolso de metade
```json
{ "contaOrigemId": "<ID da conta a pagar>", "valorTotal": 150.00, "pagadoresIds": ["Ana"], "formaPagamentoId": "Pix", "descricao": "Reembolso mercado", "rateios": [ { "contaGerencialId": "Reembolsos", "valor": 150.00 } ] }
```

### Reembolso parcelado igual à compra, com recebedor
```json
{ "contaOrigemId": "<ID de uma parcela da compra>", "parcelarIgual": true, "valorTotal": 3566.00, "pagadoresIds": ["Ana"], "recebedorId": "Matheus", "formaPagamentoId": "Pix", "descricao": "Reembolso impressora", "rateios": [ { "contaGerencialId": "Reembolsos", "valor": 3566.00 } ] }
```

### Reembolso de despesa recorrente (toda a recorrência)
```json
{ "contaOrigemId": "<ID da ocorrência>", "valorTotal": 272.00, "pagadoresIds": ["Atitude Pilates"], "recebedorId": "Michelle", "formaPagamentoId": "Pix", "dataVencimento": "2026-12-15", "descricao": "Reembolso Nextfit", "rateios": [ { "contaGerencialId": "Reembolsos", "valor": 272.00 } ] }
```
