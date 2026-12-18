---
grupo: inicio
resumo: Conceitos e regras de negócio do Controle Financeiro que valem para todas as ferramentas.
---
## Como usar este manual {#como_usar}

- `consultar_manual` sem argumentos devolve o índice de todas as ferramentas, por grupo.
- `consultar_manual` com `ferramenta` devolve o manual dela; com `secao`, só aquele trecho (ex.: `divisao`, `receitas`, `campos`, `erros_comuns`).
- Antes de usar pela primeira vez numa conversa uma ferramenta que grava, leia o manual dela. Em dúvida sobre um conceito, leia a seção correspondente desta visão geral.
- A seção **Campos** de cada ferramenta é gerada do mesmo schema que a ferramenta usa: o que está lá é exatamente o que é aceito. Campo fora do schema é recusado (não é ignorado).
- Nada é presumido por você: o que o usuário não disse e o manual não resolve, pergunte. As operações guiadas devolvem `status: "incompleto"` com as perguntas certas quando falta algo.
- Comece a conversa com `carregar_contexto` (contas, cartões, formas de pagamento, categorias, membros e fornecedores frequentes). Nomes valem no lugar de IDs em todas as ferramentas.

## Pessoas: membros da família, recebedores e pagadores {#pessoas}

Toda pessoa do cadastro tem dois papéis independentes: **pagador** (`ehPagador`) e **recebedor** (`ehRecebedor`).

- **Membro da família** = pessoa ativa marcada como pagador E recebedor. É quem pode ser *responsável* por um gasto, receber dinheiro e entrar numa divisão de despesa.
- **Fornecedor / estabelecimento** = recebedor de uma conta a pagar (Netflix, mercado, Enel…). Não precisa ser pagador.
- **Cliente / fonte pagadora** = pagador de uma conta a receber (empregador, inquilino…).
- Pessoa **inativa** não pode ser usada em lançamentos: reative-a (`gerenciar_pessoa`) ou escolha outra.
- Em `criar_lancamento`, um recebedor que não existe é cadastrado como fornecedor (com aviso no resumo). Se houver nomes parecidos, a operação pergunta; para confirmar que é alguém novo, reenvie com `cadastrarRecebedor: true`. Em `criar_recebimento` o equivalente é `cadastrarPagador: true`.
- Uma pessoa pode ter **chaves Pix** no cadastro; a marcada como padrão é usada como código de pagamento quando a conta não tem um próprio (ver *Códigos de pagamento*).

## Pagador e responsável {#pagador_responsavel}

Os nomes dos campos mudam de sentido conforme o tipo de conta:

| | Conta a pagar (despesa) | Conta a receber (receita) |
|---|---|---|
| `pagador` | membro da família **responsável** pelo gasto (de quem é a despesa nos relatórios por pessoa) | quem paga (cliente/empresa/pessoa) |
| `recebedor` | fornecedor/estabelecimento que recebe o dinheiro | membro da família que recebe |

- Em despesa, `pagador` é um só. Se o gasto é de mais de uma pessoa, use `divisaoEntrePagadores` + `modoDivisao` (ver *Divisão entre pagadores*). Sem `pagador`, a operação usa o membro padrão da categoria, depois o histórico do fornecedor e, se a família tiver um único membro, ele.
- `pagador` combinado com `divisaoEntrePagadores` precisa estar na divisão: com `modoDivisao: "unica"` ele vira o principal (dono da conta única).

## Contas a pagar e a receber {#contas}

- **Conta a pagar** = despesa (`criar_lancamento`). **Conta a receber** = receita (`criar_recebimento`). Cada parcela é uma conta.
- Status: *Pendente* (em aberto), *Vencida*, *Parcial* (pagamento parcial), *Liquidada* (baixada), *Em fatura* (compra no cartão aguardando a fatura), *Futuro* e *Cancelada*. *Futuro* é a parcela de mês posterior ao atual de recorrência, compra parcelada fora do cartão ou reembolso parcelado igual à compra; vira *Pendente* quando o mês chega.
- **Valor original** é o informado em `valor`; o **valor líquido** = original − desconto + juros + multa (ver *Componentes do valor*).
- `data` é a emissão/compra (padrão: hoje). Data futura vira emissão hoje e vencimento na data informada (aviso no resumo).
- `vencimento` (fora do cartão) é o vencimento do título; padrão: a própria data.
- Uma conta pode ter **conta vinculada** (ex.: despesa paga por você que será reembolsada por alguém). Use `contaVinculadaOrigemId` com o ID da conta contrária já existente.

## Cartão de crédito e fatura {#fatura}

- Compra no cartão = conta a pagar com forma de pagamento de cartão + `cartao`. Ela nasce **Em fatura**: não é baixada sozinha; é quitada quando a **fatura** é paga (`gerenciar_fatura` com `acao: "pagar"`). Por isso `pago`, `dataPagamento` e `contaBancaria` não valem para compra no cartão.
- **Em qual fatura a compra entra**: compras feitas ANTES do dia de fechamento do cartão entram na fatura do mês; compras NO dia do fechamento ou depois entram na fatura seguinte. Ex.: cartão que fecha dia 10 — compra no dia 09 entra na fatura do mês, compra no dia 10 vai para a próxima. Em mês curto vale o fechamento efetivo (cartão que fecha dia 30 fecha em 28/02).
- A competência da fatura é AAAA-MM; o vencimento é o dia de vencimento do cartão naquela competência. O resumo da operação mostra a fatura de destino.
- Se a fatura da data da compra já está **fechada** ou **paga**, a operação não grava: pergunta se deve lançar na próxima. Reenvie com `forcarProximaFatura: true` para lançar na próxima fatura (ou corrija a data da compra).
- Compra parcelada no cartão: cada parcela vai para uma fatura seguida (a competência é calculada uma vez pela data da compra e os meses são somados a ela).
- Fatura: *Aberta* → *Fechada* → *Paga*. Pagar liquida todas as compras e registra a saída na conta bancária; estornar o pagamento devolve as compras para *Em fatura*; reabrir volta uma fatura fechada para aberta. Compra em fatura fechada ou paga não pode ser alterada, cancelada nem estornada isoladamente.
- Para mudar a compra de fatura, altere `dataCompra` (ou o cartão) com `alterar_lancamento`; o vencimento de uma compra no cartão é sempre o da fatura.

## Parcelas {#parcelas}

- `parcelas` (1 a 120, padrão 1) divide o **valor total** em parcelas mensais em centavos; o resumo mostra "N x de R$ …".
- Fora do cartão, cada parcela vence um mês depois da anterior. No cartão, cada parcela entra numa fatura seguida.
- Na edição a quantidade de parcelas não muda (regra da tela): para mudar, cancele e lance de novo.
- Parcelamento **não** combina com recorrência: ou é parcelado, ou é recorrente mensal.
- Com `pago: true` na criação, todas as parcelas são baixadas, cada uma no seu mês.

## Recorrência {#recorrencia}

- `recorrente: true` em `criar_lancamento`/`criar_recebimento` cria o lançamento e uma **regra de recorrência mensal** ligada a ele. O próprio lançamento é a primeira ocorrência; a regra gera as seguintes.
- `recorrenciaDiaVencimento` (1 a 31; padrão: o dia do vencimento deste lançamento) e `recorrenciaTipoDia`: `diaFixo` (padrão) ou `diaUtil` (n-ésimo dia útil).
- `recorrenciaDataFim`: última cobrança (ex.: `2027-05-01` = última em maio/2027). Omitida = sem data fim. A última ocorrência não pode cair antes deste lançamento.
- **Horizonte**: as ocorrências são materializadas até o fim do mês que fica N meses à frente de hoje (padrão 6; configurável de 1 a 24 com `gerenciar_recorrencia` `acao: "configurar_horizonte"`, ou "gerar todas" até a data fim com teto de 60 meses). Um processo automático materializa mais um mês quando o mês vira. `gerar_ocorrencias` gera manualmente até uma data (teto de 24 meses, ou o teto do "gerar todas").
- **Códigos por competência**: numa recorrência a pagar, cada mês pode ter seu Pix/boleto. Na criação use `codigosPorCompetencia` (lista de `{competencia: "aaaa-mm", codigo}`); depois, `gerenciar_recorrencia` `acao: "definir_codigos_pagamento"`. A ocorrência daquele mês nasce (ou é atualizada, se já gerada e em aberto) com o código.
- Recorrência **não combina** com parcelas nem com `modoDivisao: "cada"`. Com divisão, use `modoDivisao: "unica"`: as ocorrências copiam as cotas.
- Pausar, retomar, encerrar e excluir a regra: `gerenciar_recorrencia`. Para vincular recorrência a um lançamento existente sem regra: `alterar_lancamento` com `recorrente: true`.

## Divisão entre pagadores: "unica" × "cada" {#divisao}

Quando um valor é de mais de uma pessoa, envie `divisaoEntrePagadores` (pelo menos 2 pessoas) **e** `modoDivisao`. Não existe modo padrão: sem `modoDivisao` a operação pergunta. Escolha pelo caso:

| | `"unica"` — conta única com cotas | `"cada"` — uma conta por pessoa |
|---|---|---|
| O que grava | UMA conta (com as parcelas) no principal, com a cota de cada participante | uma conta separada para cada pessoa, ligadas num grupo |
| Quando usar | valor compartilhado que é **uma cobrança só**: mercado da casa, aluguel, internet, luz, assinatura, uma compra no cartão dividida | **só** quando cada pessoa tem de fato a sua própria conta/cobrança, paga separadamente |
| Baixa | uma vez, a conta inteira | cada conta é baixada separadamente |
| Recorrência | **aceita** (as ocorrências copiam as cotas) | **não aceita** (recusado) |
| Parcelas / cartão | aceita | aceita |
| Relatórios por pessoa, resumo da pessoa, dashboard por responsável | cada participante entra com a **sua cota** | cada pessoa entra com a **sua conta** |
| Código de pagamento | um código para a conta | o código vai para a conta de cada pessoa |
| Conta vinculada de origem | fica na conta única | fica na conta do primeiro pagador |

Regra prática: se existe **um** boleto/fatura/Pix/compra para pagar, é `"unica"`. "Eu e a Ana dividimos a internet" → `"unica"`. "Cada um paga a sua mensalidade da academia, mas registre junto" → `"cada"`.

Partes da divisão (`divisaoEntrePagadores`, itens `{pagador, valor}` ou `{pagador, percentual}`):
- **Sem valor nem percentual em nenhuma parte**: divide igualmente em centavos (a última parte absorve o arredondamento).
- **Com `valor` em todas**: a soma precisa fechar exatamente o **valor total** (`valor` do lançamento, antes de desconto/juros/multa).
- **Com `percentual` em todas**: a soma precisa ser 100; os valores são calculados e a última parte fecha o total.
- Não misture valor e percentual, não repita a mesma pessoa e não deixe parte com valor zero.
- Em despesa só entram **membros da família**; em receita, pagadores cadastrados ativos.
- O principal da conta única é o `pagador` informado (se estiver na divisão) ou o primeiro da lista.
- `modoDivisao` sem `divisaoEntrePagadores` é ignorado (aviso). Para um responsável só, use `pagador`.

## Rateio por categoria {#rateio}

- `categoria` = uma categoria para o valor inteiro. Padrão: categoria do fornecedor (despesa) / do pagador (receita), depois a do histórico.
- `rateios` = o valor **líquido** dividido em várias categorias: itens `{categoria, valor}` somando exatamente o líquido, ou `{categoria, percentual}` somando 100. Categoria repetida é somada numa parte só.
- Divisão entre pagadores ≠ rateio: a divisão diz **de quem** é o gasto; o rateio diz **em que categoria** ele entra. Dá para usar os dois juntos.
- Na alteração, `categoria` substitui o rateio por 100% nela; `rateios` substitui o rateio inteiro (só por valor); mudar o valor sem mexer no rateio redistribui o rateio na mesma proporção.

## Componentes do valor: desconto, juros, multa {#componentes}

- `desconto`, `juros` e `multa` são em reais, maiores ou iguais a zero (padrão 0).
- **Valor líquido = valor − desconto + juros + multa**, e precisa ser maior que zero. É o líquido que vai para o rateio e para a baixa.
- Na divisão em contas separadas (`"cada"`), cada pessoa recebe a sua parte de cada componente, distribuída em centavos.
- Na baixa (`liquidar_lancamento`), pagar mais que o saldo vira juros/multa e atualiza o valor da conta; pagar menos é baixa parcial.

## Liquidação, estorno, cancelamento e exclusão {#liquidacao_estorno_cancelamento}

| Ação | Ferramenta | Efeito | Quando |
|---|---|---|---|
| Baixar (pagar/receber) | `liquidar_lancamento` | registra a movimentação na conta bancária; conta fica *Liquidada* (ou *Parcial*) | o dinheiro saiu/entrou |
| Baixar na criação | `criar_lancamento` com `pago: true` (ou `dataPagamento`) / `criar_recebimento` com `recebido: true` | cria já liquidado | o gasto já foi pago quando é lançado (fora do cartão) |
| Estornar | `estornar_lancamento` | desfaz a baixa: movimentações canceladas, conta volta a ficar em aberto | baixa feita por engano, ou antes de alterar/cancelar/excluir um lançamento pago |
| Cancelar | `cancelar_lancamento` | conta fica *Cancelada* e continua no histórico | a conta não vai mais acontecer, mas deve ficar registrada |
| Excluir | `excluir_lancamento` | vai para a lixeira (30 dias), some dos relatórios | lançamento feito por engano/duplicado |

- Conta liquidada não pode ser alterada, cancelada nem excluída: estorne antes.
- Com pagamento parcial, cancelar cancela só o restante (a conta fica liquidada pelo valor pago).
- A forma de pagamento pode ter **baixa automática**: o lançamento já nasce pago, saindo da conta bancária. O resumo avisa; se ainda não foi pago, use outra forma.
- Compras no cartão não são liquidadas uma a uma: pague a fatura.

## Códigos de pagamento (Pix e boleto) {#codigos_pagamento}

Campo `codigoPagamento` (contas a pagar). O tipo é detectado e validado como na tela:
- **Pix copia e cola** (com CRC válido) — identifica um pagamento só.
- **Chave Pix** — CPF, CNPJ, e-mail, telefone ou chave aleatória.
- **Linha digitável** ou **código de barras** de boleto (bancário ou de arrecadação/convênio) — identifica um pagamento só.

Regras:
- Chave Pix vale para todas as parcelas criadas; Pix copia e cola e boleto ficam só na primeira parcela (de cada pessoa, na divisão `"cada"`).
- Sem código na conta, o **código efetivo** é a **chave Pix padrão do recebedor** (cadastro da pessoa). As buscas mostram o código e a origem ("conta" ou "chave Pix padrão do recebedor").
- Na alteração, `codigoPagamento: ""` (ou null) remove o código da conta.
- Recorrência: um código por mês com `codigosPorCompetencia` (ver *Recorrência*).

## Confirmação em duas etapas {#confirmacao}

Toda ferramenta que grava funciona em duas etapas, garantidas pelo servidor:
1. Chame **só com o que o usuário informou**. Nada é gravado. A resposta é:
   - `status: "incompleto"` — pergunte ao usuário SÓ o que está em `faltando` (com as `opcoes`) e chame de novo com tudo;
   - `status: "aguardando_confirmacao"` — mostre o `resumo` (e os `avisos`) ao usuário e peça um "sim" explícito.
2. Depois do "sim", chame de novo com **exatamente os mesmos argumentos** e o código em `confirmacao`.

- O código é ligado aos argumentos exatos (a mesma intenção resolvida): mudou qualquer dado, o código não vale e um novo resumo é emitido.
- O código é de uso único (`status: "ja_executado"` se repetido), expira em 15 minutos e não vale na mesma mensagem/turno em que foi emitido. No MCP há ainda um intervalo mínimo de alguns segundos entre o resumo e a confirmação: o modelo não pode confirmar a própria escrita sozinho.
- As operações guiadas validam tudo no planejamento; várias ferramentas genéricas simulam a gravação inteira (com rollback) antes de emitir o código. Em ambos os casos, argumento inválido é recusado já na primeira chamada, sem código.
- Nunca invente nem reutilize códigos; nunca confirme sem o "sim" do usuário.

## Lote {#lote}

Ferramentas marcadas com [lote] (criar_lancamento, criar_recebimento, alterar_lancamento, liquidar_lancamento, cancelar_lancamento, excluir_lancamento, gerenciar_fatura, gerenciar_pessoa, gerenciar_categoria, gerenciar_recorrencia, restaurar_da_lixeira) aceitam vários registros numa chamada:
- `itens`: lista (até 500) de objetos, cada um com os mesmos campos da chamada individual. Com `itens`, nenhum campo de item vai no topo.
- `atomico`: `true` grava tudo ou nada; padrão `false` (cada item independente; um recusado não impede os outros).
- A primeira chamada simula cada item e devolve a prévia (ok/recusado + motivo) e **um único código** para o lote inteiro. Itens recusados na prévia são pulados na execução. Lote atômico com item recusado não recebe código.
- O resultado traz um relatório por item e um `operacaoId` para desfazer o lote inteiro.

## Lixeira {#lixeira}

- Excluir (lançamento, pessoa, categoria, regra de recorrência) manda para a **lixeira**, restaurável por **30 dias**; depois o expurgo é definitivo.
- `listar_lixeira` mostra o que está lá (mais recente primeiro, com os dias restantes); `restaurar_da_lixeira` com `tipo` e `id` traz de volta, junto com o que saiu junto (ocorrências da recorrência, memórias de estabelecimento, cadastros referenciados que também estejam na lixeira).
- Lançamento só pode ser excluído sem pagamento e sem vínculo (plano, reembolso, conciliação); para manter o histórico, cancele em vez de excluir.

## Desfazer e operacaoId {#desfazer}

- Toda escrita confirmada que gravou algo devolve `operacaoId` (individual ou lote inteiro).
- `desfazer_operacao` com esse `operacaoId`, em até **60 segundos**, desfaz tudo: criações são apagadas, alterações voltam aos valores anteriores e exclusões voltam da lixeira. É recusado se algo mudou depois. Também passa pela confirmação em duas etapas.
- Passados os 60 segundos, desfaça com a ferramenta inversa (excluir, alterar de volta, estornar, restaurar da lixeira).

## Papéis e permissões {#permissoes}

- **Visualizador** só executa ferramentas de leitura.
- **Membro** faz no MCP exatamente o que a tela deixa: lança, altera, baixa, consulta, cancela lançamentos (`cancelar_lancamento`), cria e cancela reembolsos (`criar_reembolso`, `criar_reembolso_conta_receber`, `cancelar_reembolso`, `gerenciar_reembolso_recorrente`) e pausa/retoma/encerra recorrências (`gerenciar_recorrencia`; `configurar_horizonte` é só do administrador). São só de **Administrador**: `confirmar_importacao_fatura`, `gerenciar_categoria` (também liberada para chave de API de escrita), `gerenciar_fatura`, `gerenciar_fechamento`, `gerenciar_forma_pagamento` e `gerenciar_meta_orcamento`. A recusa traz `codigo: "PERMISSAO"`.
- Chave de API com escopo de leitura não grava.

## Erros estruturados {#erros}

Erros trazem `codigo` (`ENTRADA_INVALIDA`, `REFERENCIA_NAO_ENCONTRADA`, `REFERENCIA_AMBIGUA`, `VALIDACAO`, `REGRA_NEGOCIO`, `FATURA_INDISPONIVEL`, `PERMISSAO`…), `campo`, `opcoes` e `proximoPasso`. Siga o `proximoPasso`; com `opcoes`, pergunte ao usuário qual delas — não escolha sozinho quando houver ambiguidade.
