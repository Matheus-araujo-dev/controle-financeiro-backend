# Importação e conciliação de faturas de cartão

Comportamento atual do fluxo que lê o PDF da fatura, monta uma revisão e só então grava contas.
Reúne o que antes estava em `CONCILIACAO_FATURA_20260915.md`, `FATURAS_MULTIBANCO_20260925.md` e
`BRADESCO_OCR_IMAGEM_20260925.md` (o histórico de entrega desses arquivos está no git).

## Fluxo de revisão

- `POST /api/v1/faturas/{faturaId}/conciliacoes` recebe o PDF (e a senha opcional) em multipart e cria uma
  sessão de revisão. A conciliação nunca cria contas sozinha; a revisão humana é obrigatória.
- O hash do arquivo torna a reabertura idempotente: reenviar o mesmo PDF reabre a sessão, com os avisos de
  leitura e o total do documento, sem duplicar contas.
- Na revisão, cada linha é vinculada a uma conta existente ou criada. O valor confirmado do PDF substitui
  apenas a parcela vinculada com aceite explícito, e o valor anterior fica auditado. Os demais metadados da
  conta existente prevalecem.
- Rascunhos não criam contas. Decisões confirmadas alimentam a memória por família, cartão e
  estabelecimento (sem o sufixo de parcela).
- Reembolso e recorrência reutilizam os serviços financeiros das telas. A prévia de reembolso simula divisão e
  datas e não grava nada; a confirmação aplica todas as validações de negócio.
- A listagem de revisões bancárias mostra as 50 mais recentes.

## Casamento com contas já lançadas (DE-PARA)

- Procura contas do mesmo cartão e vencimento, inclusive lançamentos manuais ainda sem `FaturaCartaoId`.
- A sugestão exige sinal, número e quantidade de parcelas compatíveis e diferença máxima de R$ 0,05.
- Datas em até três dias são aceitas; em parcelas já em andamento, uma data mais distante só é aceita quando o
  estabelecimento também coincide. Empates exigem escolha humana.
- Ao confirmar, a conta existente recebe o vínculo com a fatura; nenhum registro é duplicado.

## Compras parceladas

O valor lido é o valor da parcela. A parcela presente no PDF entra na fatura selecionada e só as posteriores
são criadas nos meses seguintes, todas com status `EmFatura`: uma linha 6/10 gera 6/10 a 10/10, sem recriar
1/10 a 5/10. Todas compartilham o grupo de parcelamento, o cadastro, os rateios e chaves idempotentes;
repetir a confirmação não duplica a série. O reembolso acompanha só as parcelas realmente cadastradas.

## Layouts suportados

Nenhum layout usa IA ou serviço externo.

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

## Conferência de totais

Os parsers de texto conferem compras + saldo anterior + pagamentos com o total impresso. Diferença de até
R$ 0,05 gera aviso explícito e mantém os valores das linhas; diferença maior impede a leitura parcial. A
tolerância cobre arredondamento do documento, não o casamento entre contas. No OCR, subtotal divergente, data
inválida, linha de compra ilegível ou documento incompleto bloqueiam a importação inteira — e mesmo com
totais corretos o OCR pode errar descrições e datas.

## Limites e operação

- Arquivo de até 20 MB (o mesmo teto de documento anexado ao agente) com assinatura `%PDF-` conferida antes do
  parser; até 20 páginas; imagens de até 40 milhões de pixels. O fallback de texto para fontes ou criptografia
  incompatíveis com o PdfPig processa até 16 MB.
- PDF protegido: a senha tem até 128 caracteres, vai ao processo local por stdin e não é gravada nem passada na
  linha de comando. Erro de senha devolve mensagem acionável sem criar contas.
- Uploads e imagens ficam em diretórios temporários, removidos ao concluir ou falhar. O OCR roda com
  concorrência limitada (metade dos processadores, de 1 a 4) e cada processo tem cancelamento e limite de três
  minutos.
- Arquivos recebidos pelo WhatsApp ficam no PostgreSQL, não no disco do container (ver
  `ARMAZENAMENTO_DE_ARQUIVOS.md`).
- Docker e CI instalam `python3`, `python3-pil`, `tesseract-ocr`, `tesseract-ocr-por` e `pypdf[crypto]`.
  `InvoiceOcr:PythonExecutable` e `InvoiceOcr:TesseractExecutable` permitem caminhos locais específicos.
- `ConciliacaoFaturaResponse` traz `avisoLeitura` e `totalDocumento` opcionais.

## Reversão

Migrations deste fluxo são aditivas e não devem ter `Down` executado em produção. Sessões de revisão e contas
já confirmadas são dados financeiros: desfazê-las usa os fluxos de cancelamento e edição, com revisão humana,
nunca remoção em massa no banco. Ao reverter uma entrega, reverta primeiro o frontend e mantenha o backend
compatível com as sessões já gravadas.
