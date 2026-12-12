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
