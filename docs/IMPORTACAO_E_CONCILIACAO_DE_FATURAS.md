# Importação e conciliação de faturas de cartão

Comportamento atual do fluxo que lê o arquivo da fatura (PDF, CSV ou OFX), monta uma revisão e só então grava contas.
Reúne o que antes estava em `CONCILIACAO_FATURA_20260915.md`, `FATURAS_MULTIBANCO_20260925.md` e
`BRADESCO_OCR_IMAGEM_20260925.md` (o histórico de entrega desses arquivos está no git).

## Fluxo único: enviar, revisar, confirmar

Existe um só caminho de importação, usado pela tela e pelo agente. Os endpoints antigos
`POST /api/v1/faturas/importar/preview`, `POST /api/v1/faturas/importar/confirmar` e o envio por fatura
`POST /api/v1/faturas/{faturaId}/conciliacoes` foram removidos, junto com o `ImportacaoFaturaService`.

1. **Envio** — `POST /api/v1/faturas/importacoes` (multipart: `arquivo`, e opcionais `senha`, `cartaoId`,
   `faturaId`) aceita PDF, CSV e OFX sem exigir cartão nem fatura. Responde `202` com o `id` do envio em
   `status = "processando"`. O arquivo fica guardado no PostgreSQL (`ArquivosBanco`, categoria
   `importacao-fatura`) até o processamento terminar.
2. **Processamento em segundo plano** — `ImportacaoFaturaWorker` consome a tabela `importacoes_fatura`
   (estado durável: um envio interrompido por reinício volta para a fila depois de 10 minutos sem sinal),
   com no máximo dois envios ao mesmo tempo e até três tentativas por envio. As etapas `fila`, `leitura`,
   `deteccao`, `sugestoes` e `concluida` aparecem em `GET /api/v1/faturas/importacoes/{id}`.
3. **Detecção** — o cartão vem, nesta ordem, do `cartaoId` informado, dos quatro dígitos finais lidos do
   arquivo comparados com os cartões ativos da família, ou do único cartão ativo. O vencimento vem do
   arquivo; quando ele não traz (CSV, OFX, PDF genérico) é calculado pelos dias de fechamento e vencimento
   do cartão a partir das compras à vista. A fatura é localizada por cartão e competência e criada quando
   não existe.
4. **Quando falta algo** — sem conseguir escolher o cartão o envio para em `aguardandoCartao` com os
   cartões candidatos; PDF protegido para em `aguardandoSenha` com o código `PDF_SENHA_OBRIGATORIA` ou
   `PDF_SENHA_INVALIDA`. `POST /api/v1/faturas/importacoes/{id}/retomar` continua com `cartaoId` ou `senha`.
   Envios parados por mais de 24 horas expiram (`IMPORTACAO_EXPIRADA`). Falhas ficam em `falhou` com uma
   mensagem legível; o detalhe técnico vai só para o log.
5. **Revisão** — o envio concluído aponta a `faturaId` e a `conciliacaoId`. A conciliação nunca cria contas
   sozinha; a revisão humana é obrigatória.
6. **Confirmação em lote** — `POST .../conciliacoes/{id}/itens/lote` vincula, cria e ignora até 100 itens
   por chamada, cada item na própria transação e com resultado individual, e devolve a sessão atualizada.
   `PUT .../conciliacoes/{id}/rascunhos` grava vários rascunhos de uma vez. Os endpoints de um item
   continuam valendo.

Outras regras da revisão:

- O hash do arquivo torna o reenvio idempotente: o mesmo arquivo reabre a sessão sem ler de novo. Um arquivo
  com bytes diferentes e os mesmos lançamentos (o banco regerou o PDF) também reabre a sessão existente.
- Cada linha é vinculada a uma conta existente ou criada. O valor confirmado do arquivo substitui apenas a
  parcela vinculada com aceite explícito, e o valor anterior fica auditado. Os demais metadados da conta
  existente prevalecem.
- Rascunhos não criam contas e pertencem só ao usuário: a sugestão automática fica em campo próprio do item
  (`sugestao`, coluna `SugestaoJson`), nunca no rascunho.
- Operações concorrentes na mesma sessão são repetidas automaticamente; se o conflito persistir a resposta é
  `409`.
- Reembolso e recorrência reutilizam os serviços financeiros das telas. A prévia de reembolso simula divisão e
  datas e não grava nada; a confirmação aplica todas as validações de negócio.
- A listagem de revisões bancárias mostra as 50 mais recentes.

## Preenchimento automático

Para cada item pendente a sessão devolve `preferencias` com a `origem` e a `confianca` do preenchimento:

- **`memoria`** — decisões confirmadas do estabelecimento, válidas para todos os cartões da família (a do
  mesmo cartão tem prioridade). Guarda descrição, pagador, recebedor, rateios, recorrência e também os campos
  do reembolso (pagadores, forma de pagamento e rateios).
- **`historico`** — sem memória, usa as contas a pagar anteriores do mesmo estabelecimento.

A chave do estabelecimento ignora o sufixo de parcela, prefixos de intermediadores, cidade, números de
pedido e acentuação; chaves antigas continuam sendo encontradas e são regravadas no formato novo quando o
item é confirmado de novo.

O pagador padrão do cartão (`Cartao.PagadorPadraoId`, opcional) vai na sessão como `pagadorPadraoId`; sem
ele, vai o único pagador ativo da família, quando há só um (mesma regra da confirmação pelo agente). Com
vários pagadores e nenhum padrão no cartão o campo vem nulo e a tela pede o pagador item a item.

Cada item pendente também traz o pagador já resolvido (`pagadorSugeridoId`) e a origem dele
(`origemPagador`), calculados por `PagadorSugeridoFatura` na mesma ordem para a tela e para o agente:

1. `memoria` — o pagador gravado na memória do estabelecimento;
2. `contaGerencial` — o **membro padrão** da conta gerencial do item (a dos rateios da memória/histórico ou,
   sem eles, a sugerida). Com rateio, só quando todas as partes têm o mesmo membro padrão; membro inativo ou
   que não é pagador não conta;
3. `sugestao` — o pagador do histórico do estabelecimento ou da sugestão automática;
4. `padrao` — o pagador padrão do cartão ou o único pagador ativo (`pagadorPadraoId`).

Sem nenhum deles o campo vem nulo.

Só os itens que memória e histórico não resolvem recebem `sugestao`: `cadastro` quando o nome do
estabelecimento casa com um recebedor cadastrado, `ia` quando vem do modelo de linguagem. A chamada ao modelo
tem tempo limitado no envio (`ConciliacaoSugestaoOptions.LimiteNoEnvio`, 8 segundos) e lentidão ou falha nunca
impedem a abertura da revisão; `POST .../conciliacoes/{id}/sugerir` pede de novo sob demanda.

Quando o recebedor é reconhecido (pelo cadastro ou pelo modelo) e nenhuma conta gerencial foi sugerida — o caso
típico é o modelo demorar mais que o limite no envio e só o casamento por nome responder (`cadastro`) — a conta
vem da conta de despesa padrão do recebedor (`Pessoa.ContaGerencialDespesaId`) ou, sem ela, da conta mais usada
nas contas a pagar desse recebedor.

`GET .../faturas/{faturaId}/conciliacoes` traz, para cada revisão, `totalItens` e `itensConciliados`.

O modelo recebe o plano de contas com código, caminho completo e tipo de cada conta lançável (ex.:
`"2.04.01 Veículo > Manutenção" (tipo:Despesa; id:…)`), os recebedores e os pagadores cadastrados. O prompt
pede para deduzir o ramo do estabelecimento pelo nome e por conhecimento geral, mesmo sem cadastro nem
histórico (oficina → manutenção do veículo, peças → veículo, vet → veterinário), e para casar o recebedor
por semelhança com quem já está cadastrado — nunca um recebedor só por ser do mesmo ramo. A `confianca`
devolvida mede a escolha da conta gerencial: recebedor não cadastrado não derruba a sugestão de conta
(sugestões abaixo de 0,5 são descartadas inteiras). Não há busca na internet: estabelecimento com nome sem
pista nenhuma continua sem conta sugerida.

## Agente de IA

`importar_fatura_cartao` (prévia, somente leitura), `confirmar_importacao_fatura` e
`iniciar_conciliacao_fatura` usam o mesmo fluxo: detecção de cartão e fatura, sessão de revisão, criação pelo
lote, parcelas futuras, memória e deduplicação. Na confirmação pelo agente (inclusive pelo WhatsApp) o
pagador vem do argumento `pagadorNome`; sem ele, da mesma ordem da tela: memória do estabelecimento, membro
padrão da conta gerencial usada no item (a sugerida ou a `contaGerencialNome` da conversa), sugestão, pagador
padrão do cartão ou único pagador ativo. Sem nenhum deles o item volta com erro pedindo o pagador.

## Casamento com contas já lançadas (DE-PARA)

- Procura contas do mesmo cartão e vencimento, inclusive lançamentos manuais ainda sem `FaturaCartaoId`.
- A sugestão exige sinal, número e quantidade de parcelas compatíveis e diferença máxima de R$ 0,05.
- Datas em até três dias são aceitas; em parcelas já em andamento, uma data mais distante só é aceita quando o
  estabelecimento também coincide. Empates exigem escolha humana.
- O estabelecimento é comparado por semelhança (mesma normalização da memória), não por igualdade exata.
- Um candidato só vem pré-selecionado (`correspondenciaClara`) quando o estabelecimento coincide ou a data
  é idêntica; valor igual em data próxima sem nenhum dos dois fica como opção a escolher.
- Conta com parcela diferente da do item (lançada 1/1 e parcelada pelo banco, por exemplo) aparece como
  candidato "a conferir" (`parcelamentoDivergente`): nunca pré-selecionado e o vínculo exige
  `aceitarParcelaDivergente`. A parcela da conta não é alterada.
- Ao confirmar, a conta existente recebe o vínculo com a fatura; nenhum registro é duplicado.

## Compras parceladas

O valor lido é o valor da parcela. A parcela presente no PDF entra na fatura selecionada e só as posteriores
são criadas nos meses seguintes, todas com status `EmFatura`: uma linha 6/10 gera 6/10 a 10/10, sem recriar
1/10 a 5/10. Todas compartilham o grupo de parcelamento, o cadastro, os rateios e chaves idempotentes;
repetir a confirmação não duplica a série. O reembolso acompanha só as parcelas realmente cadastradas.

## Layouts suportados

A leitura do arquivo não usa IA nem serviço externo (a IA só entra, depois, nas sugestões de preenchimento).

- **CSV**: a linha de cabeçalho é localizada mesmo depois de linhas de título; aceita `;`, `,` e tabulação,
  UTF-8 ou Windows-1252, datas `dd/MM/yyyy` e `yyyy-MM-dd`. A convenção de sinal é deduzida do arquivo
  (compras positivas ou negativas), estornos ficam negativos, pagamentos da fatura são descartados e a
  parcela vem da coluna própria ou do sufixo `n/m` da descrição.
- **OFX**: débitos viram compras e créditos viram estornos (valor negativo); pagamentos da fatura não entram.

- **Bradesco mensal (texto)**: parser de texto.
- **Bradesco aberto (imagem)**: o PDF exportado pelo aplicativo pode conter uma imagem longa repetida e
  recortada em páginas. As imagens passam por `IInvoiceImageOcr` (Tesseract local + Pillow). Imagens repetidas
  são lidas uma vez e faixas sobrepostas protegem as linhas nas quebras. O vencimento é o da fatura
  selecionada; o ano das compras sai da data de emissão, inclusive na virada de ano. Números de parcela que o
  extrato não informa não são inventados. Separadores de centavos e datas omitidos pelo OCR só são
  normalizados em formatos numéricos restritos. O OCR exige subtotais exatos.
- **Nubank**: só as tabelas TRANSAÇÕES; o total vem de RESUMO DA FATURA ATUAL, nunca das ofertas de
  parcelamento.
- **Mercado Pago**: só Detalhes de consumo.
- **BMG**: só Lançamentos até VALOR TOTAL DA FATURA.

Em todos: pagamentos e saldo anterior entram na conferência do total, mas não viram contas; compras repetidas
continuam independentes; estornos continuam negativos.

## Valor da fatura: total do documento e conferido

Assim que o envio é processado (a revisão é criada ou reaberta e ligada à fatura), o total lido do documento
(`TotalDocumento` — o total impresso, também na leitura parcial, nunca a soma parcial lida) vai para
`FaturaCartao.ValorDocumento` e passa a ser o valor da fatura (`ValorTotal`), sem esperar a revisão dos itens.
A soma das compras e estornos lançados continua sendo calculada e fica em `FaturaCartao.ValorConferido`.

- `GET /api/v1/faturas` e `GET /api/v1/faturas/{id}` trazem `valorTotal`, `valorConferido` e `valorDocumento`
  (nulo sem documento). A tela mostra o total do PDF e "conferido R$ X de R$ Y" quando os dois diferem.
- A conta a pagar consolidada da fatura (`EhContaDaFatura`) de uma fatura fechada, ainda não paga, acompanha o
  valor do documento (mesma regra das compras alteradas depois do fechamento). O pagamento usa esse valor e
  é permitido mesmo antes de haver itens lançados quando há total do documento.
- Uma nova importação da mesma fatura (PDF novo ou corrigido) substitui o valor do documento; reabrir o mesmo
  arquivo reaplica o mesmo total. Arquivo sem total (CSV/OFX sem resumo, confirmação pelo agente) não muda o
  valor: a fatura continua valendo a soma dos itens.
- Compras lançadas manualmente depois mudam só o conferido.
- Fatura paga não muda (nem por importação, nem por recálculo): o valor pago fica preservado.
- Cancelar um envio só é possível antes de a revisão existir, então nenhum valor foi gravado e não há o que
  reverter. Não há exclusão de revisão; uma revisão com status `Cancelada` (legado) é ignorada no backfill.
- Vários cartões: cada fatura (cartão + competência) recebe o total do próprio documento.

A migration `FaturaValorDocumento` é aditiva (`ValorConferido`, `ValorDocumento`) e faz o backfill: o conferido
recebe o total atual; faturas não pagas com revisão já processada recebem o `TotalDocumento` da revisão mais
recente (não cancelada) que o tenha, e a conta da fatura fechada, ainda não paga, acompanha.

## Conferência de totais e leitura parcial

Os parsers de texto conferem compras + saldo anterior + pagamentos com o total impresso. Diferença de até
R$ 0,05 gera aviso explícito e mantém os valores das linhas. A tolerância cobre arredondamento do documento,
não o casamento entre contas.

Diferença maior não descarta mais a leitura (Nubank, Mercado Pago, BMG e Bradesco mensal): os itens lidos são
entregues com `leituraParcial = true` e `diferencaLeitura` (total do documento menos a soma lida), tanto no
envio quanto na sessão. Enquanto a leitura parcial não for aceita, vincular e criar são recusados — no lote
(erro por item) e nos endpoints de um item (`422`). O aceite é explícito: `aceitarLeituraParcial: true` no
lote ou `POST .../conciliacoes/{id}/aceitar-leitura-parcial`; fica gravado na sessão
(`leituraParcialAceita`). Ignorar itens não exige aceite.

No OCR (Bradesco aberto) e no PDF genérico continua valendo o bloqueio: subtotal divergente, data inválida,
linha de compra ilegível ou documento incompleto impedem a importação inteira — e mesmo com totais corretos o
OCR pode errar descrições e datas.

## Limites e operação

- PDF de até 20 MB (o mesmo teto de documento anexado ao agente) com assinatura `%PDF-` conferida antes do
  parser; CSV e OFX de até 5 MB; até 20 páginas; imagens de até 40 milhões de pixels. O fallback de texto para fontes ou criptografia
  incompatíveis com o PdfPig processa até 16 MB.
- PDF protegido: a senha tem até 128 caracteres, vai ao processo local por stdin e não é gravada nem passada na
  linha de comando. Entre o envio e o processamento ela fica só em memória, por até 30 minutos: depois de um
  reinício o envio volta a `aguardandoSenha`.
- Uploads e imagens ficam em diretórios temporários, removidos ao concluir ou falhar. O OCR roda com
  concorrência limitada (metade dos processadores, de 1 a 4) e cada processo tem cancelamento e limite de três
  minutos.
- Arquivos recebidos pelo WhatsApp ficam no PostgreSQL, não no disco do container (ver
  `ARMAZENAMENTO_DE_ARQUIVOS.md`).
- Docker e CI instalam `python3`, `python3-pil`, `tesseract-ocr`, `tesseract-ocr-por` e `pypdf[crypto]`.
  `InvoiceOcr:PythonExecutable` e `InvoiceOcr:TesseractExecutable` permitem caminhos locais específicos.
- `ConciliacaoFaturaResponse` traz `avisoLeitura`, `totalDocumento`, `cartaoId`, `pagadorPadraoId`,
  `leituraParcial`, `diferencaLeitura` e `leituraParcialAceita`.
- O processamento em segundo plano lê `ImportacaoFatura:Trabalhador` da configuração: `MaximoSimultaneos` (2,
  aceito de 1 a 8), `ValidadeDoProcessamento` (10 minutos para considerar um processamento abandonado, mínimo
  de 1 minuto) e `Intervalo` (varredura a cada 5 segundos, mínimo de 1 segundo; o envio também acorda o
  executor na hora). `ImportacaoFatura:Sugestoes:LimiteNoEnvio` (8 segundos) limita a espera pelas sugestões
  de preenchimento.
- Cancelamento: `POST /api/v1/faturas/importacoes/{id}/cancelar` encerra o envio na fila, aguardando senha ou
  em processamento, com `erro.codigo = IMPORTACAO_CANCELADA`, e apaga o arquivo. O executor descarta o
  resultado de um envio cancelado durante a leitura. Repetir o cancelamento devolve o mesmo estado; envio já
  concluído ou com falha responde 422.
- A limpeza diária remove os registros de envio terminados há mais de
  `RetencaoDados:ImportacoesFaturaTerminadasDias` (30). A sessão de revisão não é apagada.

## Reversão

Migrations deste fluxo são aditivas e não devem ter `Down` executado em produção. Sessões de revisão e contas
já confirmadas são dados financeiros: desfazê-las usa os fluxos de cancelamento e edição, com revisão humana,
nunca remoção em massa no banco. Ao reverter uma entrega, reverta primeiro o frontend e mantenha o backend
compatível com as sessões já gravadas.
