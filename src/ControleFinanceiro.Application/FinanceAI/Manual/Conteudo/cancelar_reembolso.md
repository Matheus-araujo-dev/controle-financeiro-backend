---
grupo: recorrencia_reembolso
resumo: Cancela um reembolso: contas abertas geradas são canceladas e a origem é liberada (Membro e administrador, como na tela).
---
## Para que serve {#para_que_serve}

Cancela um reembolso existente: as contas geradas pelo reembolso que ainda estão abertas são canceladas e a conta de origem é liberada (pode gerar novo reembolso depois). Membro e administrador podem cancelar, como na tela.

## Quando usar e quando não usar {#quando_usar}

Use quando o reembolso foi gerado errado ou não vai acontecer. Para criar reembolso: `criar_reembolso` (a partir de conta a pagar) ou `criar_reembolso_conta_receber`.

## Regras de negócio {#regras}

- Informe `grupoReembolsoId` (vem no detalhe do lançamento) ou `lancamentoId` de qualquer conta do grupo (origem ou gerada).
- Se alguma conta gerada já foi liquidada ou paga parcialmente, é recusado: estorne a liquidação antes.

## Receitas {#receitas}

### Pelo lançamento
```json
{ "lancamentoId": "<ID da conta de origem>" }
```

### Pelo grupo
```json
{ "grupoReembolsoId": "<ID do grupo>" }
```

## Erros comuns {#erros_comuns}

- Conta gerada já recebida → `estornar_lancamento` nela antes.

## Sequência de chamadas {#sequencia}

`buscar_detalhe` (tipo conta) → `cancelar_reembolso` → "sim" → `confirmacao`.
