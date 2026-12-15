---
grupo: lote_lixeira_desfazer
resumo: Desfaz por inteiro uma escrita recente (até 60 s) pelo operacaoId.
---
## Para que serve {#para_que_serve}

Desfaz por inteiro uma escrita confirmada recente — individual ou lote — pelo `operacaoId` que ela devolveu: criações são apagadas, alterações voltam aos valores anteriores e exclusões voltam da lixeira.

## Quando usar e quando não usar {#quando_usar}

Use logo depois de uma gravação errada ("não, desfaz"). Passados 60 segundos, use a ferramenta inversa: `excluir_lancamento`, `alterar_lancamento`, `estornar_lancamento` ou `restaurar_da_lixeira`.

## Regras de negócio {#regras}

- Janela de 60 segundos desde a escrita.
- Recusado se algo do que foi gravado mudou depois.
- Também passa pela confirmação em duas etapas.

## Receitas {#receitas}

### Desfazer
```json
{ "operacaoId": "<operacaoId devolvido pela escrita>" }
```

## Erros comuns {#erros_comuns}

- Prazo esgotado → use a ferramenta inversa.
- Usar o ID do lançamento no lugar do `operacaoId` → use o `operacaoId` da resposta.

## Sequência de chamadas {#sequencia}

escrita confirmada (resposta com `operacaoId`) → `desfazer_operacao` → "sim" → `confirmacao` (ainda dentro dos 60 s).
