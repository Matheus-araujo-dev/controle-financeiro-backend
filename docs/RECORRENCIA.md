# Recorrência

Regras do ciclo mensal de recorrência (antes em `RECORRENCIA_CICLO_20260912.md`).

- Contas geradas no cartão ficam `EmFatura`; nas demais formas de pagamento, `Futuro`/`Pendente` conforme a
  data. A identidade mensal das contas de cartão evita duplicação na geração. Para as demais formas, ver o
  item INT-03 do `CODE_REVIEW.md`.
- Pausar e retomar preservam os ids das contas; a causa do cancelamento por pausa fica marcada
  (`CanceladaPorPausaRecorrencia`). `GerarAPartirDe` impede a geração retroativa depois de uma pausa longa.
- Encerramento manual exige a regra pausada antes e é definitivo (`Encerrada`). O worker encerra as regras que
  atingem a data fim.
- Nenhum lançamento histórico é removido ou reclassificado por essas operações.

## Horizonte de geração

- **Horizonte rolante, configurável por família**: as ocorrências são materializadas até o último dia do
  mês que fica N meses depois de hoje. N é `Familia.HorizonteRecorrenciaMeses` (de 1 a 24; padrão 6, que é
  o comportamento anterior). O cálculo fica em `Application/Financeiro/Recorrencias/HorizonteRecorrencia.cs`
  e vale na criação da conta recorrente, na edição que cria a regra, no "Retomar", na criação pela
  conciliação de fatura e na geração automática: o `RecorrenciaMensalWorker` roda a cada 4 horas, família
  por família, e chama `RecorrenciaAppService.GerarOcorrenciasRecorrentesNoMesAsync`, que a cada mês que
  vira materializa mais um mês.
- **"Gerar todas"** (`Familia.GerarTodasOcorrenciasRecorrencia`): as ocorrências vão até a data fim de cada
  regra, mas nunca além de **60 meses a partir de hoje** (`HorizonteRecorrencia.MesesTetoGerarTodas`). Regra
  sem data fim — ou com data fim além do teto — é gerada até o teto e continua avançando um mês por mês,
  pelo worker. O teto existe para a tabela de contas não crescer sem limite: uma regra mensal sem fim
  ocupa no máximo 61 contas futuras. Com o modo ligado, o número de meses fica guardado, mas não é usado.
- **Configuração**: `GET /api/v1/recorrencias/configuracao` (qualquer membro) e
  `PUT /api/v1/recorrencias/configuracao` (só administrador da família; `mesesAFrente` fora de 1–24 devolve
  400). A resposta traz os limites, a data do horizonte (`horizonteAte`) e o teto da geração manual
  (`limiteGeracaoManualAte`).
- **Efeito da mudança**: aumentar o horizonte (ou ligar "gerar todas") gera, na própria requisição, as
  ocorrências que faltam em todas as regras ativas da família (`ocorrenciasGeradas` na resposta); o worker
  cobriria o mesmo na execução seguinte. **Diminuir não apaga nem cancela contas já geradas**: elas
  continuam existindo e o worker só volta a gerar quando o horizonte novo passar da última ocorrência.
- **Geração manual** (`POST contas-pagar/{id}/gerar-ocorrencias` e `contas-receber/{id}/gerar-ocorrencias`):
  pode passar do horizonte rolante, mas `AteData` além de 24 meses a partir de hoje
  (`MesesMaximoGeracaoManual`) devolve 400; com "gerar todas", o teto passa a ser o de 60 meses. Em conta
  de cartão, a geração continua limitada ao horizonte da família.

## Edição e série

- A baixa parcial com "atualizar recorrência" não reescreve o modelo da regra nem as ocorrências futuras; só
  a baixa total com valor diferente do previsto atualiza o modelo.
- "Alterar futuras" aplica as mesmas guardas da edição unitária (fatura fechada ou paga, conta consolidada de
  fatura), preserva o vencimento e a competência de cada ocorrência, não toca em ocorrências liquidadas,
  parciais ou canceladas e grava tudo em uma transação.
- Regra encerrada não é reescrita pela edição de uma ocorrência antiga.

## Reembolso recorrente

Reembolso criado sobre uma ocorrência de despesa recorrente (não parcelado) acompanha a recorrência por
padrão (`AplicarNaRecorrencia` nulo/true). O modelo fica na regra da despesa (`GrupoReembolsoRecorrenteId`,
`ReembolsoRecorrenteJson`) e o `ReembolsoRecorrenteService.GerarAsync` roda ao fim de toda geração da regra
(`ContaPagarRecorrenciaService.GerarPorRegraAsync`: worker, criação, retomada, "gerar ocorrências"), criando o
reembolso de cada ocorrência não cancelada, da competência da origem em diante, que ainda não tenha reembolso
ativo (idempotente).

- **Vencimento**: dia fixo do primeiro reembolso, limitado ao último dia do mês; mês = competência da ocorrência
  + o deslocamento em meses que o primeiro reembolso tinha em relação à ocorrência de origem.
- **Status**: mês atual `Pendente`, seguintes `Futuro` (o `TransicaoStatusFuturoService` promove).
- **Encerrar** a despesa cancela, junto com as ocorrências posteriores à data fim, os reembolsos em aberto delas
  (liquidados ficam). **Pausar** cancela os reembolsos `Futuro` das ocorrências pausadas
  (`CanceladaPorPausaRecorrencia`); **retomar** os reativa. Mesmo comportamento das ocorrências da despesa.
- **Editar** (`/reembolsos/{grupo}/recorrencia/previa|propagar`): `SoEsta` ou `EstaEFuturas`; liquidados nunca
  mudam; futuras editadas individualmente são sobrescritas (marcadas na prévia); `EstaEFuturas` muda também o
  modelo.
- **Cancelar** o reembolso recorrente cancela os em aberto, mantém os liquidados e remove o modelo.
- **Backfill** (`POST /reembolsos/{grupo}/aplicar-recorrencia`): liga um reembolso avulso à recorrência e gera os
  que faltam.
