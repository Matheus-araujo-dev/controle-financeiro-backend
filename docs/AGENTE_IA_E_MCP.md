# Agente de IA operacional e servidor MCP

Este documento descreve como a LLM opera o sistema (chat interno, WhatsApp e
agentes externos via MCP) e as regras que garantem lançamentos corretos.

## Visão geral

```
Chat / WhatsApp ─┐
                 ├─> FinanceAgentService ─┐
Agente externo ──┴─> McpServidor ─────────┴─> IExecutorFerramentas ─> IFinanceTool
                                                  │                      ├─ consultas (buscar_*, listar_*...)
                                                  │                      ├─ OperacaoTool (escrita guiada)
                                                  │                      └─ demais escritas (Tools/*)
                                                  ├─ ResolvedorArgumentos (nome → ID)
                                                  └─ ConfirmacaoEscrita (2 etapas p/ toda escrita)
```

* **Um único pipeline** (`ExecutorFerramentas`): valida o JSON, troca nomes por
  IDs (`ResolvedorArgumentos`), executa e converte exceções em erros
  estruturados (`codigo`, `opcoes`, `proximoPasso`). Chat e MCP se comportam igual.
* **Regras de negócio não são duplicadas**: as operações delegam para os mesmos
  serviços das telas (`ContaPagarCriacaoService`, liquidação, transferências,
  edição/cancelamento de contas, `FaturaCartaoAppService`), gravando
  `Origem = AgenteIA` nas criações. As ferramentas antigas `gerenciar_*` ainda
  gravam direto no domínio (migração pendente, ARQ-01), mas passam pelo mesmo
  protocolo de confirmação. `confirmar_importacao_fatura` só resolve nomes
  (cartão, recebedor, conta gerencial, pagador) e delega ao fluxo único de
  importação da tela (`ImportacaoFaturaAgenteAppService`): abre a mesma sessão
  de revisão e cria pelo lote, com parcelas futuras, memória do
  estabelecimento, deduplicação contra compras já lançadas no cartão (INT-07,
  item volta como `possivelmenteDuplicadas` e só entra com
  `importarMesmoSeDuplicata`) e recusa de itens em fatura fechada.
  `importar_fatura_cartao` é a prévia somente leitura dessas regras e
  `iniciar_conciliacao_fatura` abre a revisão a partir do arquivo anexado
  (PDF, CSV ou OFX), detectando cartão e fatura. Na confirmação, cada item pode
  sobrepor recebedor/pagador/categoria e informar rateio, recorrência, reembolso,
  pagadores adicionais e o que aprender (`aprender`/`camposParaAprender`), como na
  tela de revisão; `criar_item_conciliacao` e `vincular_item_conciliacao` aceitam as
  mesmas opções. `gerenciar_item_conciliacao_bancaria` também cria o lançamento de um
  item de extrato sem movimentação (`acao=criar_lancamento`), liquidado na conta do
  extrato e já conciliado, pelo mesmo serviço do diálogo da tela.
* **Nenhuma escrita sem confirmação** (SEG-06): toda ferramenta fora de
  `FerramentasSomenteLeitura` que não tem protocolo próprio passa pelo
  `ConfirmacaoEscrita` no `ExecutorFerramentas`: a primeira chamada devolve
  `aguardando_confirmacao` (resumo dos argumentos + código) e nada grava; só a
  chamada repetida com os mesmos argumentos e o código executa. O schema e a
  descrição enviados ao modelo/cliente MCP ganham o campo `confirmacao`.
* **Validar antes de confirmar** (paridade MCP × telas): campo fora do
  `inputSchema` (typo incluído, também aninhado) é recusado com erro claro e
  sugestão do campo certo — schema enviado leva `additionalProperties: false`.
  Nas escritas genéricas só-banco (`IFerramentaComSimulacaoPrevia`), a primeira
  chamada simula a execução inteira com rollback (`ISimulacaoEscrita`): operação
  inválida pelos bloqueios do AppService da tela é recusada sem código, e o
  usuário nunca confirma um resumo que ainda vai falhar. Ferramentas com efeito
  externo (LLM/fila, arquivo: `confirmar_importacao_fatura`,
  `iniciar_conciliacao_*`, `gerenciar_importacao_whatsapp`) não simulam — o
  rollback não desfaz o efeito — e validam na execução confirmada.
  `vincular_item_conciliacao` aceita `aceitarParcelaDivergente` e
  `gerenciar_compra_planejada` tem a ação `realizar` (gera o lançamento igual à
  tela; `comprar` só muda o status).
* **Confirmação guardada no servidor** (SEG-12): o código é aleatório, vale 15
  minutos e fica em `confirmacoes_agente` (só o hash), preso à ferramenta, à
  família, ao usuário e a uma impressão SHA-256 dos dados. Ele só é aceito num
  turno posterior ao que o emitiu (o modelo não se autoconfirma na mesma
  mensagem) e é consumido uma única vez: repetir a chamada devolve
  `ja_executado` em vez de gravar de novo.
* **Confirmação no MCP** (R2-BE-34): no MCP não existe "mensagem do usuário";
  cada requisição HTTP (inclusive em lote) é um turno e o código só é aceito
  `McpServidor.EsperaMinimaConfirmacao` (10 segundos) depois do resumo. Chamadas
  seguidas do modelo cliente recebem `aguardando_confirmacao` de novo, com o
  mesmo código. É uma barreira contra a autoconfirmação imediata, não uma prova
  de presença humana: isso depende de `elicitation` do MCP ou de aprovação fora
  do canal (pendente).
* **Worker Muse** (R2-BE-38): operam a fila do provedor Muse a API key de
  escopo `Worker` (qualquer que seja o papel do dono, inclusive Membro) e a
  chave antiga (Legado) com papel `Agente`. Com
  `LlmProvider:Muse:PrefixoNomeChaveWorker` configurado, a chave também precisa
  ter **nome** (o da própria chave, não o do dono) começando com o prefixo —
  vale para Worker e Legado. Chaves de Leitura/Escrita recebem 403; chave
  revogada ou expirada não autentica. A chave Worker só lê a fila e responde:
  qualquer outro endpoint (leitura, escrita, MCP, chat, gestão) é recusado.
* **Conteúdo de terceiros marcado**: saídas de `ler_documento_anexo`,
  `buscar_importacoes_whatsapp` e `importar_fatura_cartao` levam
  `avisoConteudoExterno` (dados, não instruções); o texto do documento vai entre
  delimitadores, e no WhatsApp os campos extraídos da foto chegam como dado
  delimitado, não como fala do usuário.

## Leitura (paridade com as telas)

* `buscar_contas_a_pagar`/`buscar_contas_a_receber`: filtros ricos da tela de
  Movimentações (busca, descrição, documento, pessoa, responsável, forma, categoria,
  cartão, status vários, vencimento/emissão por período, faixa de valor, recorrente) e
  paginação (`pagina`/`limite` até 1000, com total de registros/páginas) — sem o teto
  antigo de 50, dá para enumerar o mês inteiro. `buscar_movimentacoes` e
  `buscar_transferencias` paginam do mesmo jeito. A saída continua truncada em 12.000
  caracteres pelo executor: pagine com `limite` menor para não perder itens.
* `buscar_historico` (qualquer membro) e `buscar_auditoria` (só administrador): trilha de
  auditoria legível — ação, autor pelo nome (membro, API key do membro, recorrência automática,
  sistema), origem (tela, MCP, assistente, integração, importação de fatura/WhatsApp, recorrência,
  sistema) e campos alterados como "antes → depois", com ids trocados por nomes. `buscar_auditoria`
  filtra por período, autor, origem, tipo e ação, paginada, mais recente primeiro.
* `buscar_detalhe`: detalhe individual (mesmo DTO da tela) de conta a pagar/receber,
  plano, investimento e compra planejada.
* `listar_pessoas`/`listar_categorias`: filtros e paginação das telas de cadastro,
  pelos mesmos AppServices.
* `buscar_agenda`: agenda (central de previsão do dashboard), pendências (vencidos/
  próximos + importações do WhatsApp aguardando revisão) e configuração de alertas
  (somente leitura). `simular_compra`: à vista × parcelado com juros, como a tela do
  Simulador (que calcula no cliente e não grava nada).
* `buscar_familia`: família/espaço, meu papel, membros e convites pendentes (sem
  token), somente leitura.
* **Exclusão deliberada — API keys e configuração da LLM**: não há ferramenta, nem de
  leitura. A API proíbe autenticação por API key nesses recursos (uma chave roubada
  não pode listar/gerenciar outras chaves nem a configuração da LLM); como o MCP opera
  majoritariamente por API key, expor aqui furaria essa regra. Gerenciar continua só
  na tela, com login do usuário.

## Operações guiadas (escrita)

| Ferramenta             | O que faz                                     |
|------------------------|-----------------------------------------------|
| `criar_lancamento`     | Despesa (à vista, parcelada, no cartão, já paga; desconto/juros/multa, rateio em várias categorias por valor/percentual, divisão entre pagadores, nº documento, conta vinculada de origem, baixa com data/forma próprias) |
| `criar_recebimento`    | Receita (à vista, parcelada, já recebida; mesmos campos de paridade da despesa) |
| `liquidar_lancamento`  | Baixa total/parcial com as opções do modal (forma, cancelar restante, meios divididos, atualizar valor/recorrência) |
| `criar_transferencia`  | Transferência entre contas bancárias          |
| `editar_transferencia` | Edita transferência (data, valor, contas, obs.) |
| `alterar_lancamento`   | Edição completa pela regra da tela (contraparte, forma, cartão, conta, emissão, documento, desconto/juros/multa, rateio detalhado; preserva rateio múltiplo, bloqueia fatura fechada, `propagarParaVinculada` leva descrição/vencimento/valores à conta vinculada, recorrência) |
| `cancelar_lancamento`  | Cancelamento pela regra da tela (parcial, parcelas, compra planejada, `cancelarContaVinculada` cancela a vinculada junto) |
| `estornar_lancamento`  | Estorno de baixa pela regra da tela (liquidada/parcial volta a ficar em aberto) |
| `gerenciar_fatura`     | Pagar/fechar/estornar/reabrir fatura (movimentação bancária e itens) |
| `duplicar_lancamento`  | Cópia em aberto do lançamento (mesmos dados, sem recorrência/vínculos) |
| `cancelar_reembolso`   | Cancela as contas geradas do reembolso e libera a origem (só Admin) |

`descrever_operacoes` lista **todas** as operações guiadas registradas (a lista
vem do DI, sem catálogo paralelo), com campos, tipos, obrigatoriedade e o campo
`confirmacao` do protocolo.

Protocolo (o mesmo para todas):

1. A LLM chama com **apenas o que o usuário disse**, usando nomes
   (`"recebedor": "Padaria do Zé"`, `"cartao": "final 4242"`).
2. Resposta `incompleto` → `faltando` lista só o que falta, com `opcoes`. A LLM
   pergunta isso em uma mensagem e chama de novo.
3. Resposta `aguardando_confirmacao` → `resumo` + `confirmacao` (código
   derivado dos dados). A LLM mostra o resumo e, após o "sim", repete a chamada
   com `confirmacao`. Se qualquer dado mudar, o código não confere e um novo
   resumo é gerado — nada é gravado sem confirmação do que foi exibido.
4. `concluido` → `resultado` com o que foi gravado.

Preenchimento automático (sempre exibido com a origem no resumo):
padrão do cadastro do fornecedor, histórico de lançamentos, única opção
cadastrada, contraparte identificada pela descrição e data de hoje.

Proteções:

* Nome parecido com um cadastro existente (ex.: "Fornecedor Fase 4" vs
  "Fornecedor Fase 3") gera pergunta; só cadastra com `cadastrarRecebedor=true`
  / `cadastrarPagador=true`. Números divergentes nunca contam como
  correspondência forte.
* Fatura fechada/paga → pergunta `forcarProximaFatura`.
* Liquidação: parcelas da mesma série vão para a mais antiga; descrições
  diferentes geram lista de opções; pagamento acima do saldo com baixas
  parciais é bloqueado; compras no cartão são quitadas pela fatura.
* Papel: o `ExecutorFerramentas` confere o papel antes de qualquer ferramenta.
  Visualizador não executa escrita (`PERMISSAO`); ações de administrador exigem
  Administrador, com uma exceção: `gerenciar_categoria` também aceita API key de
  escrita (contas gerenciais são cadastro operacional do agente). Chave de
  leitura e de worker continuam sem escrever, e membro logado sem papel de
  administrador continua barrado. Dentro de `gerenciar_conta_bancaria` só o
  administrador altera o saldo inicial. O papel vem de `PapelAgente`,
  o mesmo no chat, no WhatsApp e no MCP: o papel do membro na família. API key
  ligada a um membro (`api_keys.UsuarioId`) age como esse membro, com o papel
  atual dele; chave antiga sem dono usa o papel gravado na chave (`Agente`
  opera como Membro). O escopo da chave é sempre o teto (chave de leitura atua
  como Visualizador mesmo sendo de um administrador). Na fila do Muse
  (`/agente/muse/pendentes` e `/responder`) vale o escopo: a chave Worker opera a
  fila qualquer que seja o papel do dono (respeitado o prefixo de nome, se
  configurado), e não alcança nenhum outro endpoint.
* Credencial sem usuário (API key) só continua conversas criadas sem usuário.

## Paridade de cadastros e demais áreas (MCP × telas)

As ferramentas `gerenciar_*` expõem os mesmos campos dos formulários, delegando
aos AppServices da tela:

* **Pessoa**: `chavesPix` (tipo `cpfCnpj`/`email`/`telefone`/`aleatoria` + chave)
  na criação e na atualização — presente substitui a lista inteira, `[]`/`null`
  remove todas, omitido mantém. `listar_pessoas` mostra o cadastro completo,
  inclusive as chaves.
* **Limpar campo anulável**: em toda atualização parcial, campo omitido mantém o
  valor atual e `null` (ou `""`) limpa, como apagar o campo na tela. O resumo de
  confirmação mostra `(limpar)` e a impressão do código distingue omitir de limpar.
* **Cartão/conta bancária/categoria**: ícone e cor; cartão também expõe os
  padrões da fatura (`recebedorPadraoFaturaId`, `formaPagamentoPadraoFaturaId`,
  `pagadorPadraoId`) e categoria a conta de reembolso
  (`contaGerencialContrariaId`) — todos aceitam nome ou ID.
* **Plano**: ação `atualizar` e `formaPagamentoId`/`recebedorId`/
  `contaGerencialId` na criação e na atualização (conta a pagar ao adiantar).
  **Investimento**: ação `atualizar` do cadastro (nome, emissor, tipo, liquidez,
  vencimento, taxa), além de atualizar valor e encerrar.
* **Recorrência** (`gerenciar_recorrencia`, só Admin): `encerrar` aceita
  `dataFim` escolhida (ocorrências não liquidadas depois dela são canceladas;
  sem `dataFim`, pausa e encerra hoje); `gerar_ocorrencias` gera uma regra até
  `ateData` (teto de geração manual) ou todas até o horizonte da família;
  `configurar_horizonte` altera meses à frente/`gerarTodas` como na tela
  (aumentar gera o que falta). O horizonte atual vem em `listar_recorrencias`.
* **Importação WhatsApp**: ação `excluir` apaga importação, itens e arquivo
  (também `DELETE /api/v1/importacoes-whatsapp/{id}`); recusado se já gerou
  lançamentos financeiros.

## Limites de custo (SEG-08)

* Anexos: até 10 MB para imagem/áudio e 20 MB para documentos (API e WhatsApp).
* A imagem vai ao modelo só na primeira rodada; as seguintes usam o modelo rápido.
* Sem anexo, as ferramentas que leem o anexo não são enviadas ao modelo.
* Ferramentas por rodada: `SelecaoFerramentas` envia as consultas básicas e as
  ferramentas sem grupo sempre; os grupos opcionais (cartões, faturas,
  investimentos, geração de arquivos etc.) entram por palavra-chave da mensagem,
  por anexo ou por já terem sido usados na conversa. A seleção é heurística.
* Anthropic: `system` com `cache_control` (cache de prompt de ferramentas + system).
* Orçamento diário por família: `FinanceAI:Orcamento:TokensDiariosPorFamilia`
  (padrão 2.000.000; 0 desativa). O consumo fica em `consumos_llm_diarios`;
  acima do teto o agente responde com aviso amigável sem chamar o provedor.
  O decorator `LlmComOrcamento` envolve todo cliente de LLM, então leitura de
  documento, transcrição e visão fora do chat também contam e param no teto.

## Servidor MCP

* **Endpoint**: `POST /api/v1/mcp` (Streamable HTTP, sem sessão, respostas JSON).
  `GET`/`DELETE` retornam 405.
* **Protocolo**: JSON-RPC 2.0, versões `2025-06-18`, `2025-03-26`, `2024-11-05`.
  Métodos: `initialize`, `ping`, `tools/list`, `tools/call`,
  `resources/list`, `resources/read`, `resources/templates/list`, `prompts/list`.
  Lotes e notificações (202) suportados.
* **Manual completo entregue a todo cliente**: as `instructions` do `initialize`
  trazem as regras essenciais e a ordem de ler o manual completo antes de operar
  (texto curto: clientes truncam instruções longas). O manual inteiro
  (`src/ControleFinanceiro.Application/FinanceAI/Manual/ManualCompleto.md`,
  embutido) sai no recurso `manual://completo` (`text/markdown`) e na ferramenta
  `consultar_manual` com `ferramenta=manual_completo` e `parte=1..N`. O catálogo
  de ferramentas dentro dele é gerado do schema; `ManualCompletoTests` falha se
  o arquivo divergir — regrave com `CF_UPDATE_MANUAL=1 dotnet test` e revise o diff.
* **Autenticação**: JWT do app **ou** API key (criada em *Configurações → API keys*):
  * `Authorization: Bearer cfk_...` (formato padrão de clientes MCP), ou
  * `X-Api-Key: cfk_...`.
  A chave opera no workspace dela. Chaves novas ficam ligadas a quem as criou
  (`UsuarioId`): o `sub` é o id do membro (autoria dos lançamentos), o papel é
  o papel atual dele na família e a claim `api_key_id` identifica a chave. Se o
  dono sai da família, a chave passa a responder 401. Chave sem dono (anterior
  a essa mudança) mantém o comportamento antigo: o papel padrão `Agente` atua
  como Membro.
* **Segurança**: header `Origin` só é aceito se estiver em `Cors:AllowedOrigins`
  (proteção contra DNS rebinding), `MCP-Protocol-Version` inválido → 400,
  corpo limitado a 1 MB, lote com no máximo 20 mensagens, política de rate
  limit própria (`Mcp`) por requisição e, além dela, 60 `tools/call` por minuto
  por credencial (erro JSON-RPC `-32029` acima disso).
* **Ferramentas**: as mesmas do chat, exceto a que depende de anexo
  (`ler_documento_anexo`). `iniciar_conciliacao_fatura`/`iniciar_conciliacao_bancaria`
  aceitam o arquivo em `arquivoBase64` + `nomeArquivo` nos argumentos (limite prático
  de ~700 KB pelo corpo de 1 MiB; os limites da tela — fatura 20 MB PDF/5 MB texto,
  extrato 5 MB — continuam nos serviços, e arquivo maior vai pela tela ou anexo do
  chat). `annotations.readOnlyHint`
  marca consultas; arquivos gerados (planilhas/PDF) voltam como `resource_link`.
  Os arquivos gerados ficam no PostgreSQL e saem após 7 dias (ver
  `ARMAZENAMENTO_DE_ARQUIVOS.md`).
  `structuredContent` traz o JSON da ferramenta e `isError` indica falha.

### Exemplo de configuração de cliente

```json
{
  "mcpServers": {
    "controle-financeiro": {
      "type": "http",
      "url": "https://<backend>/api/v1/mcp",
      "headers": { "Authorization": "Bearer cfk_SUA_CHAVE" }
    }
  }
}
```

Fluxo sugerido para o agente externo: `carregar_contexto` → operações guiadas
seguindo o protocolo acima.

## Histórico da conversa (chat)

`HistoricoConversa` reenvia as últimas 24 mensagens; os 3 turnos mais recentes
incluem as chamadas de ferramenta nativas (tool_use/tool_result) com saídas
truncadas em 3.000 caracteres, para a LLM continuar uma operação pendente
("sim", "pode lançar") sem repetir perguntas. Limite de 15 rodadas de
ferramentas por mensagem.

## Anexos pelo agente/MCP

`buscar_anexos` lista e `gerenciar_anexos` anexa/baixa/exclui, pelo mesmo
`AnexoAppService` da tela (PDF/JPG/PNG/WEBP/TXT com assinatura conferida, até 10 MB;
entidades contas-pagar, contas-receber, faturas e compras-planejadas). No MCP o upload
vai em `arquivoBase64` + `nomeArquivo` (limite prático ~700 KB pelo corpo de 1 MiB;
arquivo maior vai pela tela ou anexo do chat). Baixar devolve o arquivo como
`resource_link` (arquivo gerado, expira em 7 dias) — base64 no texto da ferramenta não
é viável pelo teto de 12.000 caracteres da saída.
