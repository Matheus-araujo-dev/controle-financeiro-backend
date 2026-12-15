---
grupo: alertas
resumo: Mostra a configuração de alertas do usuário (tipos, canais, antecedências, horários, fuso e e-mail).
---
## Para que serve {#para_que_serve}

Devolve, para cada tipo de alerta, se está ativo, os canais (`push`, `email`, `tela` inicial) e as antecedências em dias; os horários de envio do dia (HH:mm), o fuso, o e-mail de destino e as recorrências com a marca "avisar". Também devolve `tiposDisponiveis` com os códigos aceitos. Somente leitura.

## Quando usar e quando não usar {#quando_usar}

Use antes de `atualizar_configuracao_alertas`, para saber o estado atual e os códigos dos tipos.

Não use para listar os alertas de hoje → `buscar_alertas`.

## Regras de negócio {#regras}

- Tipos: `ContaPagarVencendo`, `ContaReceberVencendo`, `FaturaFechando`, `FaturaVencendo`, `RecorrenciaImportante`, `ContasVencidas`, `LimiteCategoria`.
- A configuração é por usuário, não por espaço.

## Receitas {#receitas}

### Ver configuração
```json
{}
```
