# Dashboard e faturas

Regras do resumo financeiro, da saúde de caixa e dos alertas de cobrança. Reúne o que antes estava em
`FINANCIAL_IMPLEMENTATION.md`, `NEG07_CASH_HEALTH.md` e `NEG08_ANOMALIES.md` (o histórico de validação e
entrega está no git).

## Obrigação consolidada da fatura

Ao fechar uma fatura cujo cartão tem recebedor e forma de pagamento padrão, o sistema cria uma conta a pagar
consolidada; os itens originais continuam `EmFatura`.

- `DashboardResumoService` soma os itens `EmFatura` enquanto não existir obrigação consolidada não cancelada
  para a fatura. Quando ela existe, só a obrigação entra no total — a mesma compra nunca conta duas vezes.
- A associação considera o vínculo explícito com a fatura e, para compras manuais sem `FaturaCartaoId`, o
  cartão e o mês de vencimento usados na sincronização.
- Reabrir o fechamento cancela a obrigação consolidada (preservando identidade e movimentações estornadas que a
  referenciam); um novo fechamento cria outra, porque obrigações canceladas são ignoradas na checagem.
- O resumo carrega só as pessoas presentes nas listas de contas vencidas/a vencer, e as compras importadas são
  lidas por projeção dos campos usados.

## Saúde e previsão de caixa

Leitura do fluxo oficial do mês: primeiro saldo negativo, menor saldo, saldo final, variação e composição
diária, consolidando todas as contas (a interface identifica esse escopo).

- Não equivale a conciliação nem garante que os cadastros estejam completos.
- Usa a mesma regra de obrigação consolidada do resumo.
- Quando uma importação já foi materializada em conta, vale a conta; a informação importada continua servindo
  de semente para projeções futuras.
- Previsões ainda não materializadas não têm lançamento navegável.
- O frontend recusa dados de outro mês, série incompleta e erro como diagnóstico de saúde.

## Alertas de cobranças (anomalias)

`GET /api/v1/dashboard/anomalias?mesReferencia=yyyy-MM` — regras determinísticas, sem IA e sem escrita.
Exige autenticação e respeita o workspace; o mês vai de 0002-01 a 9998-12. A resposta traz mês, início do
histórico, `completo`, `contasAnalisadas` e itens com regra, valor atual, mediana e evidências (ids, datas e
valores das contas).

Recorte por `DataEmissao`: o mês selecionado e os três anteriores, todas as contas e cartões. Entram só contas
positivas, não canceladas e não parceladas; itens de cartão são elegíveis, a obrigação consolidada não.
Projeções e importações não materializadas ficam de fora. O limite é 5.000 contas elegíveis: ao encontrar a
5.001ª, `completo=false` e os itens vêm vazios, sem declarar ausência de problemas.

Regras:

- **Duplicidade provável**: descrição normalizada (espaços e caixa), mesmo recebedor, responsável, conta,
  cartão, data e valor — inclusive entre regras de recorrência distintas. Mostra todos os ids; não confirma a
  duplicidade.
- As comparações exigem exatamente uma cobrança em cada um dos quatro meses, no mesmo contexto e sem misturar
  regras de recorrência. A referência é a mediana dos três meses anteriores; sem histórico ou com mês ambíguo,
  não há comparação.
- **Aumento recorrente**: mesma regra de recorrência, ao menos 20% e R$ 10 acima da mediana.
- **Valor incomum não recorrente**: ao menos 50% e R$ 50 acima da mediana.
- **Revisar recorrência**: quatro meses consecutivos da mesma recorrência, como convite para confirmar a
  necessidade (não há dado de uso para afirmar assinatura esquecida).

Os sinais exigem revisão humana: resultado vazio não garante ausência de cobranças indevidas.

## Compra de cartão e fatura (rodada 2)

- Só a conta consolidada da fatura é liquidada. Liquidar direto uma compra de cartão (vinculada ou não a
  fatura) devolve 400: o pagamento é feito pela fatura.
- Editar uma compra trocando o cartão ou o vencimento reatribui o vínculo com a fatura; retirar o cartão
  limpa o vínculo. A fatura de destino também é conferida: se estiver fechada ou paga, a edição é recusada.
- Remover da fatura é recusado quando algum reembolso das parcelas já foi recebido (total ou parcialmente);
  remover parcelas do meio só apaga os reembolsos e anexos das parcelas removidas.
- O saldo atual da conta bancária, como o do dashboard, considera as movimentações realizadas até hoje;
  movimentação com data futura ainda não entra.
- No fechamento mensal, os totais de vencidos de contas a pagar ignoram a conta consolidada da fatura, como
  os demais totais.
