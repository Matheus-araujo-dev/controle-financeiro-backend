---
grupo: cadastros
resumo: Cria ou atualiza contas bancárias.
---
## Para que serve {#para_que_serve}

Contas bancárias com saldo inicial, ícone, cor e responsável (pessoa da família). Como na tela, Administrador e Membro alteram o saldo inicial e a data dele. O responsável da conta é o responsável mostrado nas transferências do extrato: saída → responsável da conta de origem; entrada → da conta de destino.

## Quando usar e quando não usar {#quando_usar}

Use para: cadastrar conta nova.

Não use para:
- Saldo → `buscar_saldo_atual`.

## Receitas {#receitas}

### Criar
```json
{ "acao": "criar", "nome": "Poupança", "saldoInicial": 0 }
```

### Definir o responsável
```json
{ "acao": "atualizar", "contaBancariaId": "<id>", "responsavelNome": "Ana" }
```
`responsavelPessoaId` (GUID) tem precedência sobre `responsavelNome`; `"responsavelPessoaId": null` remove o responsável. A pessoa precisa existir na família e não estar arquivada.
