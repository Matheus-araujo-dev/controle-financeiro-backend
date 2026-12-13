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

- **Horizonte rolante**: as ocorrências são materializadas até o último dia do mês que fica
  `HorizonteRecorrencia.MesesAFrente` (6) meses depois de hoje
  (`Application/Financeiro/Recorrencias/HorizonteRecorrencia.cs`). Vale na criação da conta recorrente, na
  edição que cria a regra, no "Retomar" e na geração automática: o `RecorrenciaMensalWorker` roda a cada
  4 horas e chama `RecorrenciaAppService.GerarOcorrenciasRecorrentesNoMesAsync`, que a cada mês que vira
  materializa mais um mês.
- **Geração manual** (`POST contas-pagar/{id}/gerar-ocorrencias` e `contas-receber/{id}/gerar-ocorrencias`):
  pode passar do horizonte rolante, mas `AteData` além de `MesesMaximoGeracaoManual` (24) meses a partir de
  hoje devolve 400. Em conta de cartão, a geração continua limitada ao horizonte rolante.
- O horizonte é fixo no código. Torná-lo configurável por família exige coluna nova (migration) e está
  listado como pendente na Rodada 2 do `CODE_REVIEW.md` (R2-BE-31).

## Edição e série

- A baixa parcial com "atualizar recorrência" não reescreve o modelo da regra nem as ocorrências futuras; só
  a baixa total com valor diferente do previsto atualiza o modelo.
- "Alterar futuras" aplica as mesmas guardas da edição unitária (fatura fechada ou paga, conta consolidada de
  fatura), preserva o vencimento e a competência de cada ocorrência, não toca em ocorrências liquidadas,
  parciais ou canceladas e grava tudo em uma transação.
- Regra encerrada não é reescrita pela edição de uma ocorrência antiga.
