# Code review completo do backend

**Data:** 2026-12-11
**Base revisada:** branch `develop` (commit `1748e64`)
**Repositório:** controle-financeiro-backend (.NET 10, clean architecture)

## 1. Escopo e método

A revisão foi feita por leitura de código, dividida em oito áreas. Cada área gerou um relatório; este documento consolida todos eles, sem refazer a revisão.

| Área | Volume lido |
|---|---|
| Domain + SharedKernel | 93 arquivos (~6.100 linhas), todos por inteiro |
| Application/Financeiro | 43 arquivos (~7.540 linhas), todos por inteiro |
| Agente de IA (Application/FinanceAI, Api/Mcp, controllers do agente, Infrastructure/FinanceAI) | 123 arquivos (~13.400 linhas), todos por inteiro |
| Application: ImportacoesWhatsapp, Conciliacao, Dashboard, PlanejamentoCompras, Anexos | 40 arquivos (~5.940 linhas), todos por inteiro |
| Application: Cadastros, Common, Identidade, Bootstrap, Privacidade + Contracts | 106 arquivos (~7.400 linhas); em Contracts, DTOs de resposta de vários módulos foram só percorridos |
| Api (host, pipeline, auth, controllers) | 62 arquivos (~5.300 linhas) |
| Infrastructure (exceto FinanceAI) | 116 arquivos (~10.400 linhas); a migration `20260701001639_InitialCreate.cs` (1.594 linhas) não foi lida |
| tests/, raiz, docs/, Dockerfile e CI | 16 docs e 14 arquivos de raiz por inteiro; os 181 arquivos de teste (~30.800 linhas, 1.167 testes) foram varridos por script e ~20 lidos por inteiro; os ~22 mil linhas de Api.Tests não foram lidos linha a linha |

**Limites do método — leia antes de usar os achados:**

- Os achados vêm de **leitura estática**. A suíte de testes não foi executada, a aplicação não foi executada e nada foi compilado para esta revisão.
- Apenas dois achados foram **reproduzidos** em execução, ambos com script isolado: **INT-02** (parser CSV multiplica valores por 100) e **LOG-01** (regex do parser OFX da conciliação bancária).
- **INT-04** (parcelamento com desconto/juros) foi conferido por simulação aritmética da mesma lógica, não por execução do código.
- A área de testes usou um relatório de cobertura já existente na máquina (`TestResults/coverage-report/Summary.txt`, 82,3% de linhas, 68,3% de ramos).
- Nada foi verificado em produção: banco, variáveis e volumes do Railway não foram inspecionados. Onde o impacto depende disso, o item diz "não verificado".
- Itens marcados nos relatórios como hipótese não confirmada estão sinalizados no próprio item.

**Convenção de caminhos** (para encurtar as referências):

| Prefixo | Caminho real |
|---|---|
| `Domain/` | `src/ControleFinanceiro.Domain/` |
| `App/` | `src/ControleFinanceiro.Application/` |
| `Infra/` | `src/ControleFinanceiro.Infrastructure/` |
| `Api/` | `src/ControleFinanceiro.Api/` |
| `Contracts/` | `src/ControleFinanceiro.Contracts/` |
| `SharedKernel/` | `src/ControleFinanceiro.SharedKernel/` |

Os números de linha são os informados pelos relatórios sobre a base revisada. Quando o mesmo problema foi apontado por mais de uma área, virou um item só, com a severidade mais alta entre as atribuídas (a divergência é anotada no item).

## 2. Resumo executivo

O backend tem base sólida (ver seção 12): filtro global de tenant em todas as entidades de tenant, concorrência otimista nas entidades financeiras principais, sessão com refresh token opaco e rotação, domínio não anêmico e boa suíte de integração no núcleo financeiro. Os riscos se concentram em cinco frentes:

1. **Dados financeiros duplicados ou com valor errado.** Parser CSV multiplica valores por 100 (INT-02), recorrência gera duplicatas (INT-03, INT-09, INT-10), importação de fatura não deduplica contra lançamentos manuais (INT-07), criação de conta não é atômica (INT-08) e três migrations de "dedup" apagam compras legítimas (INT-01).
2. **Regras de fatura de cartão com definições concorrentes.** A competência de uma compra é derivada por fórmulas diferentes em cada caso de uso (INT-06), o total da fatura é escrito com três semânticas (INT-15) e os dashboards contam a mesma despesa mais de uma vez (INT-16).
3. **Autorização incompleta.** Papéis Membro/Visualizador não são aplicados na API REST (SEG-02), a trilha de auditoria não tem tenant (SEG-03), o vínculo de telefone WhatsApp não é verificado (SEG-04) e o esquecimento LGPD é incompleto (SEG-09, LOG-04).
4. **Agente de IA grava fora das regras das telas.** Cerca de 20 ferramentas de escrita manipulam o domínio direto (ARQ-01, INT-17, INT-18, INT-19), sem confirmação garantida em código (SEG-06, SEG-12).
5. **Componentes que não funcionam sem que nada acuse.** Web Push (LOG-06), e-mail via Resend (LOG-07), seis configurações EF nunca aplicadas (INT-21), parser OFX da conciliação (LOG-01), chave de LLM perdida a cada deploy (LOG-03).

### Contagem por severidade

| Tema | CRÍTICO | ALTO | MÉDIO | BAIXO | Total |
|---|---:|---:|---:|---:|---:|
| Segurança (SEG) | 1 | 9 | 22 | 6 | 38 |
| Integridade de dados e regras financeiras (INT) | 3 | 19 | 22 | 2 | 46 |
| Lógica/bugs (LOG) | 0 | 7 | 16 | 11 | 34 |
| Arquitetura e DDD (ARQ) | 0 | 2 | 8 | 8 | 18 |
| Clean code e boas práticas (CC) | 0 | 0 | 1 | 10 | 11 |
| Performance/otimização (PERF) | 0 | 1 | 4 | 6 | 11 |
| Testes e CI (TST) | 0 | 4 | 4 | 4 | 12 |
| Limpeza de arquivos (LIM) | 0 | 0 | 4 | 3 | 7 |
| Melhorias de produto/fluxo (PRD) | 0 | 0 | 5 | 4 | 9 |
| **Total** | **4** | **42** | **86** | **54** | **186** |

Os oito relatórios somavam 205 achados; 19 foram fundidos por tratarem do mesmo problema. Além dos 186 itens acima, a seção 10 lista 67 itens de código morto e 43 de documentação desatualizada, que os relatórios trouxeram sem severidade (aqui tratados como BAIXO).

**Status:** cada item traz o próprio status. Até esta data: **SEG-01** corrigido no PR #245; **SEG-02**, **SEG-05** corrigidos e **SEG-03** mitigado no PR #248; **INT-01** e **LOG-33** parciais (PRs #247 e #248); **SEG-07** e **SEG-19** corrigidos e **SEG-13** parcial no PR #253. **INT-02** e **INT-03** corrigidos no PR #250 e **LOG-05** no PR #251; **INT-04**, **INT-05** e **INT-42** corrigidos e **INT-13** e **LOG-09** parciais no PR #256 (que também extrai o parser de valor para `ValorMonetarioParser`, usado por CSV, OFX e PDF de fatura e pelo extrato da conciliação). **INT-06** parcial no PR #258 (liquidar/estornar a conta da fatura passa a usar a competência por vencimento; falta persistir a competência/`FaturaCartaoId` no item). No PR #268 (plataforma): **SEG-09**, **SEG-10**, **INT-21**, **LOG-03**, **LOG-04** e **LOG-06** corrigidos, **LOG-05** e **LOG-07** concluídos (iniciados no #251) e **INT-08** parcial. No PR #266: **INT-07**, **INT-12**, **INT-14**, **LOG-01** e **LOG-02** corrigidos (e **INT-13** concluído). **INT-09**, **INT-10**, **INT-11**, **INT-15**, **INT-16** e **PERF-01** corrigidos no PR #267. Na limpeza da branch `claude/limpeza-backend`: **LIM-01** corrigido, **LIM-06** e **LIM-C67** parciais, **LIM-C62** a **LIM-C65** removidos. No PR #276 (segurança 2): **SEG-08**, **SEG-12** a **SEG-18**, **SEG-20** a **SEG-26**, **SEG-28** a **SEG-30**, **SEG-32**, **SEG-34** a **SEG-36**, **LOG-32** e **LIM-02** a **LIM-07** corrigidos; **SEG-11**, **SEG-37** e **SEG-38** parciais; validação do `nonce` do login Google no backend (opcional até o frontend enviar). No PR #275 (integridade): **INT-06**, **INT-08**, **INT-13** e **INT-23** a **INT-41**, **INT-43** a **INT-46** corrigidos; **INT-01** continua parcial (falta só apurar o dano em produção). **LOG-12** corrigido no PR #277. No PR #279 (lógica): **LOG-08** a **LOG-11**, **LOG-13** a **LOG-20**, **LOG-22** a **LOG-31**, **LOG-33** e **LOG-34** corrigidos (**LOG-09** e **LOG-33** concluídos; **LOG-24** já resolvido pelo LOG-05, com teste de regressão). No PR #282 (testes): **TST-01** a **TST-07** e **TST-09** a **TST-12** corrigidos, **TST-08** parcial e **LIM-C67** concluído. Os demais estão **Aberto**.

**Dependências do frontend atendidas no PR #281:** ARQ-01 — `ProxyReverso:MaximoSaltos` (padrão 1; use 2 com o rewrite same-origin da Vercel), `ProxyReverso:RedesConhecidas`/`ProxiesConhecidos` e `Auth:RefreshCookieSameSite` (`Lax`/`Strict`/`None`; vazio mantém `None` em produção); o CORS continua. API-12 — o cookie da troca de workspace já usava o mesmo `RefreshTokenCookie` do login (LOG-32), então segue a mesma configuração. ARQ-02 — `cancelarContaVinculada` nos cancelamentos e `propagarParaVinculada` nas edições de contas a pagar e a receber, numa transação (descrição, vencimento e valores; rateios redistribuídos na proporção; vinculada liquidada, cancelada ou em fatura dá 400 e desfaz tudo). PERF-08 — `GET /conciliacoes/paginado?page&pageSize&busca&contaBancariaId` e `contaBancariaNome` no resumo. BUG-20 — `summary.porContaBancaria` em `GET /movimentacoes` (todas as páginas, transferências incluídas). PROD-01 — `valorCompra` opcional em `RealizarCompraPlanejadaRequest`. API-13 — `aPagar`/`aReceber` no resumo financeiro da pessoa, do ponto de vista dela (pagadora ou recebedora de contas a pagar e a receber) e `direcao` em `contasRecentes`; os campos antigos foram mantidos.

**Contrato de liquidação (achado API-02 da revisão do frontend):** a tela de liquidação permite dividir o pagamento em mais de um meio/conta, mas o contrato não tinha campo para isso e a divisão era descartada. No PR #258, `LiquidarContaPagarRequest` e `LiquidarContaReceberRequest` ganharam o campo opcional `meiosPagamento` (`[{ contaBancariaId, valor, formaPagamentoId? }]`): cada item gera uma movimentação realizada na sua conta bancária, a soma precisa ser igual a `valorLiquidacao` (e ao valor efetivamente movimentado, no caso da conta gerada pela fatura) e `contaBancariaId` do request precisa ser uma das contas da lista. Sem o campo (ou com lista vazia) o comportamento é o anterior. Não houve migration: o domínio já aceitava várias movimentações realizadas por conta (liquidação parcial). Limite conhecido: a forma de pagamento por meio é só validada, não persistida — `MovimentacaoFinanceira` não tem `FormaPagamentoId`, como já acontecia com `formaPagamentoId` do request.

---

## 3. Segurança

### SEG-01 — Download anônimo de arquivos gerados pelo agente, de qualquer família
- **Severidade:** CRÍTICO · **Status:** Corrigido no PR #245
- **Onde:** `Infra/FinanceAI/LocalAgentFileService.cs:22-38`; `Api/Controllers/AgenteController.cs:247-267`
- **Problema:** `BaixarArquivo` é `[AllowAnonymous]` e recebe `fileId` e `nomeArquivo` como texto livre. `LerAsync` faz `Directory.GetFiles(BasePath, nomeArquivo, SearchOption.AllDirectories).Where(f => f.Contains(fileId))`: o nome é usado como padrão de busca (aceita `*` e `?`), a busca percorre os diretórios de todas as famílias e o `fileId` é comparado por substring do caminho inteiro. `SalvarAsync` também faz `Path.Combine(dir, nomeArquivo)` sem sanitizar, e pasta inexistente gera 500.
- **Impacto:** `GET /api/v1/agente/arquivos/-/*.xlsx` (ou `/a/*`) sem autenticação devolve o primeiro arquivo gerado de qualquer família. Variando o padrão e o trecho de `fileId` dá para enumerar relatórios, PDFs e planilhas financeiras de todos os tenants. Classes sem nenhum teste (0% de cobertura).
- **Correção recomendada:** rota `{fileId:guid}`; caminho exato em vez de busca; validar `Path.GetFileName(nome) == nome` e rejeitar `*`/`?`; exigir autenticação e conferir a família, ou URL assinada com expiração se o link precisar abrir fora do app. Teste de API cobrindo curinga, GUID inexistente e outra família.

### SEG-02 — Papéis Membro/Visualizador não são aplicados na API REST
- **Severidade:** ALTO · **Status:** Corrigido no PR #248
- **Onde:** todos os controllers de negócio (ex.: `Api/Controllers/ContasPagarController.cs:48-166`, `TransferenciasController.cs:36-57`, `FaturasController.cs:52-93`, `FechamentosController.cs:20-30`, `PlanosController.cs:36-95`); `App/Cadastros/*/*AppService.cs` (nenhum recebe `ICurrentUser`); `App/Cadastros/ContasGerenciais/ContaGerencialAppService.cs:332`; únicas checagens: `App/Identidade/FamiliaAppService.cs:378-391`, `App/Identidade/ApiKeyAppService.cs:93-106`, `App/FinanceAI/ConfiguracaoLlmAppService.cs:188`; enum em `Domain/Identidade/MembroFamilia.cs:5-10`
- **Problema:** o papel vai no JWT, mas nenhum controller, policy ou app service de cadastro/financeiro o consulta. "Visualizador só consulta" existe apenas nas ferramentas do agente de IA. Nenhum controller usa `Roles`/`Policy`.
- **Impacto:** um convidado Visualizador chama `POST /api/v1/contas-pagar/{id}/liquidar`, `DELETE /api/v1/transferencias/{id}`, `POST /api/v1/fechamentos/2026-11/reabrir` ou `POST /api/v1/faturas/{id}/pagar` com o próprio JWT e a operação é executada. Ações que as ferramentas tratam como "só administrador" (fechamento) estão abertas a qualquer Membro. `seed-plano-inicial` é aberto a qualquer papel, enquanto o equivalente em `FamiliaAppService.cs:120` exige administrador.
- **Correção recomendada:** políticas no `AddAuthorization` (`PodeEscrever` = papel em {Administrador, Membro, Agente}; `Administrador`) aplicadas por convenção a todo verbo não-GET, com allowlist para auth, aceite de convite e seleção de família, e policy `Administrador` explícita nos endpoints administrativos. Cobrir API key com papel "Agente".

### SEG-03 — Trilha de auditoria sem tenant, exposta por id (IDOR entre famílias)
- **Severidade:** ALTO (um relatório classificou como MÉDIO, por depender de vazamento de GUID) · **Status:** Mitigado no PR #248 (checagem de tenant antes de ler o histórico; a coluna `FamiliaId` na auditoria segue aberta)
- **Onde:** `Infra/Persistence/AppDbContext.cs:56-67`; `Infra/Persistence/AuditTrailEntry.cs:5-13`; `Infra/Persistence/Configurations/AuditTrailEntryConfiguration.cs`; `App/Financeiro/ContasPagar/ContaPagarQueryService.cs:730-734`; `App/Financeiro/ContasReceber/ContaReceberQueryService.cs:418-422`; `Api/Controllers/ContasPagarController.cs:168-173`
- **Problema:** `AuditTrailEntry` herda de `Entity`, não de `TenantEntity`: não tem `FamiliaId` nem filtro global. `ObterHistoricoAsync` consulta por `EntityName` + `EntityId` sem antes carregar a conta pelo DbSet filtrado.
- **Impacto:** usuário autenticado da família A chama `/historico` com o id de uma conta da família B e recebe antes/depois de cada alteração (descrição, valores, pessoas, observação) e o e-mail de quem alterou. É o único ponto de leitura sem isolamento encontrado nessas áreas. Também não é possível apagar a auditoria de uma família (LGPD).
- **Correção recomendada:** paliativo imediato: nos dois `ObterHistoricoAsync`, `AnyAsync(c => c.Id == id)` no DbSet filtrado e 404. Definitivo: `FamiliaId` em `AuditTrailEntry`, preenchido em `CriarAuditTrail`, filtro em `GetAuditEntriesAsync` e migration com backfill.

### SEG-04 — Vínculo de telefone WhatsApp marcado como verificado sem verificação e sem unicidade
- **Severidade:** ALTO (um relatório classificou como MÉDIO, sem ter verificado o cadastro) · **Status:** Corrigido no PR #261 (o número só fica ativo quando o código enviado a ele volta pelo próprio WhatsApp; índice único em `Telefone` onde `Ativo`; a migration desativa os números ativos em mais de uma conta. Vínculos ativos com número único foram mantidos sem reverificação)
- **Onde:** `Api/Controllers/PerfilWhatsappController.cs:50-68`; `Domain/FinanceAI/WhatsappUsuario.cs:31-42`; `App/FinanceAI/WhatsappMensagemService.cs:23-26`; `App/ImportacoesWhatsapp/ImportacaoWhatsappProcessamentoService.cs:125-130`; `Infra/Persistence/Configurations/WhatsappUsuarioConfiguration.cs:13-15`
- **Problema:** `PUT /api/v1/perfil/whatsapp` aceita qualquer número e chama `Verificar(agora)` na hora (ou `AtualizarTelefone`, que também ativa). O índice em `Telefone` não é único. A mensagem recebida é roteada por `IgnoreQueryFilters().FirstOrDefault(Telefone && Ativo)` sem ordenação. O login é aberto a qualquer conta Google.
- **Impacto:** (a) atacante cadastra o número da vítima; passam a existir duas linhas ativas e o banco decide qual vem primeiro — mensagens, comprovantes e faturas da vítima podem ser gravados no workspace do atacante (garantido se a vítima ainda não tinha cadastro). (b) Usuário com dois workspaces que cadastra o número em cada um tem roteamento não determinístico. (c) Alertas de vencimento vão para número de terceiro.
- **Correção recomendada:** índice único filtrado em `Telefone` onde `Ativo`; `Criar`/`AtualizarTelefone` deixam `Ativo=false` e a ativação só ocorre após o usuário devolver um código enviado pelo bot. No controller, buscar a linha com `IgnoreQueryFilters()` e decidir explicitamente o workspace. Exige migration e tratamento de duplicatas existentes.

### SEG-05 — Rate limit de endpoints anônimos particionado pelo IP do proxy
- **Severidade:** ALTO · **Status:** Corrigido no PR #248
- **Onde:** `Api/Program.cs:99-119` (partição), `:267-272` (pipeline); `Api/Controllers/AuthController.cs:12`; `Api/Controllers/ImportacoesWhatsappController.cs:38`; ausência de `UseForwardedHeaders` em `Program.cs` e no `Dockerfile`
- **Problema:** para requisição não autenticada a chave é `Connection.RemoteIpAddress`. Atrás do proxy de borda do Railway e sem `UseForwardedHeaders`, todo cliente anônimo cai na mesma partição. `auth/google`, `auth/refresh`, `auth/logout` e o webhook de importação compartilham a política Strict (5/min).
- **Impacto:** 5 `POST /api/v1/auth/refresh` por minuto, de qualquer lugar, fazem todos os usuários receberem 429 no login e no refresh. Sem ataque: duas pessoas com algumas abas no mesmo minuto já esgotam o limite.
- **Correção recomendada:** `app.UseForwardedHeaders()` no início do pipeline (`XForwardedFor | XForwardedProto`, `KnownProxies`/`ForwardLimit` ajustados ao Railway). Política própria e mais folgada para o refresh. Efeito colateral bom: `UseHttpsRedirection` (`Program.cs:258`) passa a ver o esquema real.

### SEG-06 — Ferramentas de escrita antigas sem confirmação em código, expostas a conteúdo não confiável
- **Severidade:** ALTO · **Status:** Corrigido no PR #269 (toda ferramenta de escrita sem protocolo próprio passa pelo `ConfirmacaoEscrita` no `ExecutorFerramentas`: a primeira chamada só devolve resumo e código, que vale apenas para os mesmos argumentos, família e usuário; vale para chat, WhatsApp e MCP. Saídas de documento anexo, importações do WhatsApp e PDF de fatura vêm marcadas como conteúdo de terceiros, e os campos de foto no WhatsApp entram como dado delimitado)
- **Onde:** regra só no prompt em `App/FinanceAI/FinanceAgentSystemPrompt.cs:35-36`; laço em `App/FinanceAI/FinanceAgentService.cs:99-121`; fontes não confiáveis em `App/FinanceAI/Tools/LerDocumentoAnexoTool.cs` (até 15.000 caracteres sem delimitador), `App/FinanceAI/Tools/BuscarImportacoesWhatsappTool.cs` (`textoBruto`, `payloadSugerido`), `App/FinanceAI/WhatsappMensagemService.cs:145-156`
- **Problema:** `cancelar_lancamento`, `alterar_lancamento`, `gerenciar_*`, `confirmar_importacao_fatura_cartao`, `criar_reembolso` e as de conciliação gravam na primeira chamada; a única barreira é a frase "peça confirmação" do system prompt. Texto de PDF/planilha anexado, texto bruto de mensagens importadas e campos extraídos de imagem entram no contexto sem marcação de dado não confiável. No WhatsApp, o texto extraído da imagem é concatenado na fala do próprio usuário.
- **Impacto:** um PDF de terceiros com instruções embutidas pode levar o modelo, em até 15 rodadas, a executar escritas reais sem que o usuário veja um resumo. No MCP o cliente externo decide tudo e não há confirmação alguma.
- **Correção recomendada:** (1) no `ExecutorFerramentas`, classificar cada ferramenta como leitura/escrita e exigir para escrita o protocolo de duas etapas, ou bloquear escritas antigas no turno em que houve leitura de conteúdo externo; (2) envolver saídas de `ler_documento_anexo`/`buscar_importacoes_whatsapp` em delimitador com aviso de conteúdo de terceiros; (3) no WhatsApp, enviar os campos da imagem como dado extraído, não como fala do usuário.

### SEG-07 — SSRF pela `BaseUrl` do provedor de LLM compatível
- **Severidade:** ALTO · **Status:** Corrigido no PR #253 (só `https` para destino público, validado ao salvar, ao usar configuração já gravada e na conexão, sobre o IP resolvido; a `BaseUrl` do appsettings continua livre para o operador). O corpo de erro do provedor em log/exceção segue em SEG-33
- **Onde:** `App/FinanceAI/ConfiguracaoLlmAppService.cs:171-173`; `Infra/FinanceAI/ResolvingLlmClient.cs:73-81`; `Infra/FinanceAI/OpenAiCompatibleLlmClient.cs:52-58,146-148`
- **Problema:** a validação só exige URI absoluta. O administrador da família define qualquer URL (http, IP interno, `*.railway.internal`, `169.254.169.254`); o backend faz POST nela a cada mensagem, o corpo de erro vai para log e exceção, e o `content` de uma resposta 2xx volta ao usuário.
- **Impacto:** todo usuário que se cadastra vira Administrador da própria família (`App/Identidade/AuthAppService.cs:158`), então qualquer conta consegue sondar a rede privada (banco, bridge do WhatsApp) e observar status/corpo das respostas.
- **Correção recomendada:** exigir `https`, resolver o host e recusar IPs privados/loopback/link-local, opcionalmente allowlist de hosts; não devolver corpo de erro do provedor ao cliente.

### SEG-08 — Agente sem limite de custo: anexos de 128 MB, todas as ferramentas a cada rodada, sem orçamento por família
- **Severidade:** ALTO · **Status:** Corrigido nos PRs #269 e #276 (#269: anexos de 10/20 MB, imagem só na primeira rodada, ferramentas de anexo só com anexo, cache do prompt e orçamento diário por família; #276: o decorator `LlmComOrcamento` envolve todo cliente de LLM e de visão, então insights, categorização, leitura de documento e visão do WhatsApp contam e param no teto; `SelecaoFerramentas` envia por rodada só as consultas básicas e os grupos pedidos pela mensagem, pelo anexo ou já usados na conversa. A escolha do subconjunto é por palavras-chave, não por classificação de intenção)
- **Onde:** `Api/Controllers/AgenteController.cs:45,194` (`RequestSizeLimit(134_217_728)`); `App/FinanceAI/FinanceAgentService.cs:26,58,80-83,170,200`; `Infra/FinanceAI/DocumentReaderService.cs`; `Infra/FinanceAI/AnthropicLlmClient.cs:29` (sem `cache_control`); `Api/Configuration/RateLimitPolicies.cs:11-12`
- **Problema:** imagem/áudio são lidos inteiros e convertidos para base64 sem teto; as ~60 definições de ferramenta e o system prompt vão em cada uma das até 15 rodadas, sem cache de prompt; com imagem, todas as rodadas usam o modelo mais caro; o único freio é 30 mensagens/minuto. Não há contador de tokens por família/dia.
- **Impacto:** uma mensagem com imagem pode gerar 15 chamadas ao modelo caro com a imagem reenviada em todas. Upload de 100 MB aloca ~230 MB no container. Em família que usa a chave global, o custo sai do dono do sistema.
- **Correção recomendada:** limitar anexo no controller (ex.: 10 MB imagem/áudio, 20 MB documento); ativar cache de prompt em system+tools; enviar a imagem só na primeira rodada; somar tokens por família/dia e recusar acima de um teto; enviar só o subconjunto relevante de ferramentas.

### SEG-09 — Esquecimento LGPD incompleto: participação, API keys, família órfã e sessão ativa permanecem
- **Severidade:** ALTO · **Status:** Corrigido no PR #268 (numa única gravação: anonimiza, revoga refresh tokens, remove participações em famílias, WhatsApp, config de alerta WhatsApp, push, preferências de notificação e conversas de IA; família que fica sem membros é desativada e tem as API keys revogadas; único administrador com outros membros recebe 422 pedindo a transferência; access token deixa de valer na hora porque o `OnTokenValidated` do SelfJwt confere `Usuario.Ativo`. Fica de fora: exclusão física dos dados financeiros da família desativada e a `Pessoa` com nome/CPF do usuário, que exigem uma rotina de expurgo própria)
- **Onde:** `App/Privacidade/PrivacidadeAppService.cs:13-48`
- **Problema:** o método anonimiza `Usuario`, revoga refresh tokens e remove `WhatsappUsuarios`, mas (a) não remove `MembroFamilia`; (b) não revoga `ApiKeys` da família quando ele é o único membro; (c) não trata único administrador (`FamiliaAppService.cs:331` só protege remover/alterar papel); (d) não toca em push subscriptions, configuração de notificação, conversas de IA nem em `Pessoa` com nome/CPF do usuário; (e) o access token continua válido até expirar (30 min), pois nada revalida `Usuario.Ativo`.
- **Impacto:** dono solo pede exclusão → família e dados financeiros ficam para sempre no banco, sem ninguém com acesso, e as API keys continuam autenticando. Em família compartilhada, "Usuário Removido" continua listado; se era o único admin, a família fica sem administrador. O comentário "obrigação legal de guarda" (linha 9) não se aplica a finanças pessoais.
- **Correção recomendada:** no mesmo `SaveChanges`, remover participações; se único membro, excluir (ou agendar exclusão) o workspace e revogar API keys; se único admin com outros membros, bloquear pedindo transferência; remover push/config de notificação. Ver também LOG-04 e SEG-26.

### SEG-10 — Validators FluentValidation registrados mas nunca executados
- **Severidade:** ALTO · **Status:** Corrigido no PR #268 (`ValidacaoRequestFilter` global resolve `IValidator<T>` de cada argumento da action e responde 400 `VALIDATION_ERROR` com os erros por campo; a regra de `Id` obrigatório no corpo do PUT foi retirada porque o id vem da rota e o frontend não o envia)
- **Onde:** `App/DependencyInjection.cs:15`; `App/Common/Validation/ContaPagarValidator.cs` e `ContaReceberValidator.cs` (337 linhas)
- **Problema:** `AddValidatorsFromAssemblyContaining` registra os validators, mas não há `IValidator<>` injetado, auto-validação nem `IPipelineBehavior` em `src`. Só os testes instanciam essas classes.
- **Impacto:** regras que só existem ali (máx. 360 parcelas, `PrecisionScale(18,2)`, desconto/juros/multa ≥ 0, tamanhos de texto, soma dos rateios) não protegem a API. Os testes dão falsa sensação de cobertura.
- **Correção recomendada:** ligar de fato (action filter que resolve `IValidator<T>` e devolve o `ApiErrorResponse` padrão; regras hoje dormentes passam a rejeitar requests) — recomendado — ou apagar validators, testes e os dois pacotes.

### SEG-11 — Auditoria e logs gravam segredos e payloads grandes, sem retenção
- **Severidade:** MÉDIO · **Status:** Parcial no PR #276 (redação por nome e por sufixo — `Hash`, `Secret`, `Senha`/`Password` — mais os campos citados e dados pessoais por entidade; textos acima de 1.000 caracteres omitidos; `AiMensagem`, `AiToolCall`, `RefreshToken`, `MuseLlmSolicitacao`, `ConfirmacaoAgente` e `ConsumoLlmDiario` fora da auditoria; `Modified` grava só as propriedades alteradas; o enricher de log mascara em profundidade. Retenção no PR #281: a limpeza diária apaga auditoria com mais de `RetencaoDados:AuditoriaDias` (padrão 365), ligada por padrão (`RetencaoDados:Habilitada`). Falta: a exclusão de entidades é por lista negativa, não allowlist)
- **Onde:** `SharedKernel/Common/AuditTrailEntry.cs:43-84, 100-107`; `SharedKernel/Logging/SensitiveDataEnricher.cs:10-28, 34-40`; `Infra/Persistence/AppDbContext.cs:312-395`
- **Problema:** toda `AuditableEntity` gera linha com o objeto inteiro antes e depois; a redação casa nome exato de propriedade. Ficam em claro: `ApiKey.KeyHash`/`KeyPrefix`, `RefreshToken.TokenHash`/`SubstituidoPorTokenHash`, `ConviteFamilia.TokenHash`/`EmailConvidado`, `ConfiguracaoLlm.ChaveProtegida`, `PushSubscription.Endpoint`/`P256dh`/`Auth`, `WhatsappUsuario.Telefone`, `Usuario.Email`/`GoogleSubject`, `ImportacaoWhatsapp.Remetente`/`TextoBruto`, `AiMensagem.Conteudo`. `MuseLlmSolicitacao.RequestJson/ResponseJson` e `ItemImportadoWhatsapp.PayloadSugeridoJson` são copiados duas vezes a cada mudança de status. O enricher de log só mascara escalares de primeiro nível com nome exato ("Email", "Telefone", "Cpf", "TokenHash" passam).
- **Impacto:** quem lê a tabela de auditoria ou um dump obtém hashes de refresh token e API key, o segredo do push e o ciphertext da chave de LLM, mesmo depois de apagados na origem. A tabela cresce sem limite.
- **Correção recomendada:** auditar por allowlist (entidades financeiras e cadastros), excluindo entidades de volume (`AiMensagem`, `AiToolCall`, `RefreshToken`, `MuseLlmSolicitacao`); gravar só propriedades alteradas em `Modified`; incluir na redação `TokenHash`, `KeyHash`, `KeyPrefix`, `SubstituidoPorTokenHash`, `ChaveProtegida`, `Auth`, `P256dh`, `Endpoint`, `GoogleSubject`.

### SEG-12 — Código de confirmação determinístico: o modelo se autoconfirma e chamadas repetidas duplicam lançamentos
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (código aleatório guardado só como hash em `confirmacoes_agente`, com validade de 15 minutos, preso a ferramenta, família, usuário e impressão SHA-256 dos dados; só vale num turno posterior ao da emissão e é consumido uma vez com `ExecuteUpdate` atômico — repetir devolve `ja_executado`)
- **Onde:** `App/FinanceAI/Agente/Operacoes/OperacaoTool.cs:74,105-110`; `App/FinanceAI/FinanceAgentService.cs:99-121`; `App/FinanceAI/Agente/HistoricoConversa.cs`
- **Problema:** o código é `cf-` + 10 hex de SHA-256(operação|família|usuário|dados), sem nonce, validade, estado no servidor ou vínculo com um turno do usuário. A resposta `aguardando_confirmacao` entrega o código ao próprio modelo; depois de `concluido`, a mesma chamada continua válida.
- **Impacto:** (a) o modelo repete a chamada com `confirmacao` e grava sem o "sim" do usuário; (b) "sim" duas vezes ou reenvio do cliente MCP gera dois lançamentos idênticos.
- **Correção recomendada:** gravar a confirmação pendente (código aleatório, hash dos dados, conversa, expiração ~15 min, uso único), aceitar só código emitido em turno anterior e marcar como consumido ao concluir.

### SEG-13 — Papéis inconsistentes entre ferramentas do agente; escopo de Membro prometido no prompt não existe
- **Severidade:** MÉDIO · **Status:** Corrigido nos PRs #253, #261 e #276 (#276: `saldoInicial`/`dataSaldoInicial` em `GerenciarContaBancariaTool` só com Administrador; as checagens de papel repetidas nas ferramentas `gerenciar_*` e de importação saíram, ficando o `ExecutorFerramentas` como ponto único)
- **Onde:** sem checagem de papel: `App/FinanceAI/Tools/CriarItemConciliacaoTool.cs`, `GerenciarImportacaoWhatsappTool.cs`, `GerenciarItemConciliacaoBancariaTool.cs`, `GerenciarItemImportacaoWhatsappTool.cs`, `IgnorarItemConciliacaoTool.cs`, `VincularItemConciliacaoTool.cs`, `IniciarConciliacaoBancariaTool.cs`, `IniciarConciliacaoFaturaTool.cs`; `App/FinanceAI/FinanceAgentSystemPrompt.cs:17`; `App/FinanceAI/Tools/BuscarGastosPorMembroTool.cs:35`; `App/FinanceAI/Agente/Operacoes/OperacaoTool.cs:40`
- **Problema:** três padrões convivem (sem checagem, só bloqueia Visualizador, só Administrador). Um Visualizador cria lançamentos por `criar_item_conciliacao` e confirma importações de WhatsApp. O prompt diz "Membro consulta os próprios dados", mas `ToolContext` nem carrega a pessoa do usuário. `GerenciarContaBancariaTool` permite a Membro alterar `saldoInicial`.
- **Impacto:** o papel Visualizador não protege nada nessas 8 ferramentas; como o REST também não valida papel (SEG-02), o agente é hoje o único lugar com alguma regra, e ela é inconsistente.
- **Correção recomendada:** declarar o papel mínimo na interface (`PapelMinimo` em `IFinanceTool`) e validar uma vez no `ExecutorFerramentas`; remover checagens espalhadas; corrigir a frase do prompt ou implementar o filtro.

### SEG-14 — Chamada por API key continua conversa de qualquer usuário da família e usa papel diferente do MCP
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (credencial sem usuário só continua conversas com `UsuarioId` vazio; `PapelAgente` resolve o papel igual no chat, WhatsApp e MCP: papel do membro ou, para API key, o gravado na chave)
- **Onde:** `App/FinanceAI/FinanceAgentService.cs:223`, `:304-326`; `Api/Controllers/AgenteController.cs:91,123`; `Api/Mcp/McpServidor.cs:220-223`
- **Problema:** com API key, `UserId` não é GUID, vira `Guid.Empty`, e a checagem de dono da conversa é pulada. O papel no chat é `membro?.Papel ?? Membro`, enquanto no MCP é o papel gravado na chave.
- **Impacto:** uma API key chamando `POST /agente/perguntar` com o `conversaId` de outra pessoa recebe o histórico dela e grava mensagens nela. Chave "Administrador" é admin no MCP e Membro no chat.
- **Correção recomendada:** para credencial sem usuário, só permitir conversas com `UsuarioId == Guid.Empty`; um único serviço de resolução de papel para chat e MCP.

### SEG-15 — MCP: lote JSON-RPC sem limite e rate limit padrão em vez do de IA
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (lote limitado a 20 mensagens; política própria `Mcp`; cada `tools/call` conta em 60/min por credencial, com erro JSON-RPC `-32029`)
- **Onde:** `Api/Mcp/McpServidor.cs:52-65`; `Api/Controllers/McpController.cs:25-26`
- **Problema:** um único POST pode trazer um array com quantas `tools/call` couberem em 1 MB, executadas em sequência; a política aplicada é `StandardPolicy` (100/min).
- **Impacto:** um cliente com API key executa centenas de escritas ou gerações de PDF/Excel em uma requisição, contando como 1 no rate limit.
- **Correção recomendada:** limitar o lote (ex.: 20 itens), contar cada `tools/call` e usar política própria.

### SEG-16 — Arquivos gerados pelo agente nunca são apagados; geradores sem limites
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (limpeza diária remove arquivos gerados com mais de 7 dias; limites de 4000 px e 1.000 pontos no gráfico, 50 mil linhas/100 colunas/20 abas no Excel, 50 slides e 200 mil caracteres no PDF; datas do Excel só em formatos explícitos (ISO e dd/MM/aaaa). Desde o PR #280 (ARQ-02) esses arquivos ficam no PostgreSQL e a limpeza os apaga lá)
- **Onde:** `Infra/FinanceAI/LocalAgentFileService.cs:7,15`; `App/FinanceAI/Tools/GerarGraficoTool.cs`, `GerarExcelTool.cs`, `GerarPdfTool.cs`, `GerarApresentacaoTool.cs`; `Infra/FinanceAI/ContentGenerationService.cs:129`
- **Problema:** `App_Data/agente-gerados` é caminho relativo no container e não há limpeza; `largura`/`altura` do gráfico, número de linhas e de slides não têm teto; `DateTime.TryParse` dependente de cultura converte textos em data no Excel.
- **Impacto:** link de relatório quebra após redeploy (ver ARQ-02); um pedido de gráfico 20000x20000 aloca memória suficiente para derrubar o container.
- **Correção recomendada:** bucket/volume com expiração (ex.: 7 dias) e job de limpeza; limites nos geradores (ex.: 4000 px, 50 mil linhas, 50 slides).

### SEG-17 — Confirmação de importação de fatura não valida ids e valores por item
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (valor zero recusado — negativo segue como estorno; forma de pagamento precisa ser cartão da família; recebedor precisa ser `EhRecebedor`; contas gerenciais dos itens e a padrão passam pelo `ContaGerencialLancamentoValidator` como Despesa)
- **Onde:** `App/Financeiro/Importacao/ImportacaoFaturaService.cs:115,186,188-221`
- **Problema:** `request.FormaPagamentoId` e `item.ContaGerencialId` são usados sem checar existência no workspace, tipo Despesa/folha ou `EhCartao`; `item.Valor` não é validado (negativo é aceito via `RateioPlano.CreateSigned`); recebedor não exige `EhRecebedor`. Todo o conteúdo dos itens vem do cliente, não do preview.
- **Impacto:** conta de cartão com forma de pagamento não-cartão ou rateio em conta gerencial de receita/sintética/de outro workspace (a FK aceita), distorcendo orçamento; valores arbitrários.
- **Correção recomendada:** reutilizar `ContaGerencialLancamentoValidator` e a validação de forma de pagamento do helper; exigir valor > 0 ou tratar crédito explicitamente.

### SEG-18 — Webhook de importação: remetente desconhecido cai na família padrão; erros engolidos sem log
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (remetente sem vínculo é recusado; o fallback para a família padrão só com `Identidade:AceitarRemetenteDesconhecidoNaFamiliaPadrao=true`, ligado apenas no `appsettings.Development.json`; a falha é logada e o cancelamento não é capturado)
- **Onde:** `App/ImportacoesWhatsapp/ImportacaoWhatsappProcessamentoService.cs:116-143` e `190-193`
- **Problema:** se o telefone não está em `WhatsappUsuarios`, a importação é gravada em `IdentidadeOptions.FamiliaPadraoId`. O `catch (Exception)` da linha 190 transforma qualquer falha (inclusive cancelamento e bugs) em "Falha ao integrar..." sem logar a exceção.
- **Impacto:** qualquer número que escreva para o bridge injeta documentos na fila de revisão da família padrão. Falhas reais do extrator ficam sem diagnóstico.
- **Correção recomendada:** rejeitar remetente não vinculado quando houver mais de uma família (ou restringir o fallback a desenvolvimento); injetar `ILogger`; não capturar cancelamento.

### SEG-19 — Link de compra planejada aceita qualquer esquema de URL
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #253 (domínio aceita só `http`/`https`; `Enum.IsDefined` em prioridade e status)
- **Onde:** `App/PlanejamentoCompras/PlanejamentoCompraAppService.cs:244, 290`; `Domain/PlanejamentoCompras/PlanejamentoCompra.cs:119-122`
- **Problema:** a validação só exige URI absoluta; `javascript:` e `data:` passam. No mesmo arquivo, `Enum.TryParse` sem `Enum.IsDefined` (linhas 388, 398) aceita `"99"` como prioridade/status.
- **Impacto:** um membro grava `javascript:` no link; se o frontend renderiza como `href`, outro membro que clicar executa script na sessão dele (frontend não verificado).
- **Correção recomendada:** aceitar apenas `http`/`https` no domínio; `Enum.IsDefined` nos dois pontos.

### SEG-20 — Upload de PDF de fatura aceita até 128 MB
- **Severidade:** MÉDIO (um relatório classificou como BAIXO) · **Status:** Corrigido no PR #276 (limite de 20 MB, igual ao documento anexado ao agente, e assinatura `%PDF-` conferida no primeiro KB antes do parser)
- **Onde:** `App/Financeiro/Importacao/PdfFaturaUpload.cs:5-6`; `App/Conciliacao/ConciliacaoFaturaAppService.cs:26-38`
- **Problema:** o limite é checado em streaming, mas 128 MB é duas ordens de grandeza acima do necessário, e o arquivo é hasheado e entregue ao parser de PDF. A extensão `.pdf` é a única validação de tipo. Os outros limites do sistema são 5 MB (extrato) e 10 MB (anexos e webhook).
- **Impacto:** usuário autenticado consegue ocupar CPU/memória/disco temporário do container com poucos uploads simultâneos.
- **Correção recomendada:** reduzir para 10–20 MB e checar a assinatura `%PDF-`; alinhar e documentar um limite único.

### SEG-21 — Papel e participação ficam congelados no JWT; sessões não são revogadas ao remover/rebaixar membro
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (a cada requisição JWT o servidor confere usuário ativo, participação e papel no banco e recusa a sessão desatualizada; ações administrativas validam o papel no banco; remover membro revoga os refresh tokens dele)
- **Onde:** `App/Identidade/FamiliaAppService.cs:289-329` e `378-391`; `App/Identidade/ApiKeyAppService.cs:93-106`; `Infra/Identity/HttpCurrentUser.cs:29-42`
- **Problema:** `ExigirFamiliaAdministrada` e o tenant corrente vêm só das claims. `RemoverMembroAsync`/`AlterarPapelMembroAsync` não revogam refresh tokens nem há revalidação de participação por requisição.
- **Impacto:** por até 30 minutos o JWT antigo continua lendo/escrevendo no workspace; se era admin, continua criando convites e API keys (que sobrevivem à remoção).
- **Correção recomendada:** nas ações administrativas, validar o papel no banco em vez da claim; ao remover membro, revogar os refresh tokens dele.

### SEG-22 — Convite aceito automaticamente no login por e-mail, sem `email_verified` e sem consentimento
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (exige `email_verified`; o primeiro login cria o workspace próprio e o convite aparece em `GET /familias/convites-recebidos` para aceite explícito; o aceite por token compara o e-mail. Falta a tela de convites recebidos no frontend)
- **Onde:** `App/Identidade/AuthAppService.cs:123-139`; `Infra/Identity/GoogleTokenValidator.cs:21-32`; `App/Identidade/FamiliaAppService.cs:229-254`
- **Problema:** no primeiro login, se existir convite pendente para o e-mail, o usuário entra direto na família de quem convidou e não ganha workspace próprio. `EmailVerified` não é lido. O aceite por token não confere o e-mail do convidado.
- **Impacto:** quem souber o e-mail de alguém ainda não cadastrado cria um convite; no primeiro acesso a vítima cai dentro do workspace do terceiro e passa a lançar dados lá. No sentido inverso, o link funciona para qualquer conta logada que tenha o token.
- **Correção recomendada:** exigir `EmailVerified == true`; criar o workspace próprio e mostrar o convite para aceite explícito; no aceite por token, comparar e-mail sem diferenciar maiúsculas. Muda o onboarding de convidados.

### SEG-23 — `ConverterPapel` aceita valores numéricos fora do enum
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (`Enum.IsDefined` em `ConverterPapel`)
- **Onde:** `App/Identidade/FamiliaAppService.cs:450-460`
- **Problema:** `Enum.TryParse<PapelFamilia>("7", …)` retorna true; não há `Enum.IsDefined` (o `McpServidor.cs:221` faz essa checagem).
- **Impacto:** `PUT membros/{id}/papel` com `{"papel":"7"}` grava papel "7" (coluna string); nenhuma comparação de papel reconhece o membro. O mesmo vale para convites.
- **Correção recomendada:** acrescentar `&& Enum.IsDefined(resultado)`.

### SEG-24 — Contracts quase sem validação declarativa de tamanho/intervalo
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (`StringLength`/`Range`/`EmailAddress` nos requests citados e teto nos campos base64; validade de API key entre agora e 1 ano)
- **Onde:** só 6 arquivos de Contracts usam DataAnnotations. Exemplos sem limite: `Contracts/Familias/FamiliaContracts.cs:43-44`; `Contracts/Auth/ApiKeyContracts.cs:4-5` (`ExpiraEmUtc` aceita data passada ou ano 9999, anulando o padrão de 90 dias de `ApiKeyAppService.cs:36`); `Contracts/Alertas/AlertasContracts.cs:12-21`; `Contracts/Agente/WhatsappContracts.cs:6` e ImportacoesWhatsappContracts (`MidiaBase64`/`ArquivoBase64` sem teto)
- **Problema:** requests de escrita sem `[StringLength]`/`[Range]`/`[EmailAddress]`.
- **Impacto:** `PUT familias/minha` com nome de 300 caracteres passa pelo domínio e estoura no banco → 500. Administrador cria API key que nunca expira.
- **Correção recomendada:** anotações nos requests de escrita citados e limite de validade (máx. 1 ano, mínimo "agora") em `CriarAsync`.

### SEG-25 — Sem limpeza de refresh tokens e sem detecção de reuso; troca de workspace acumula sessões
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (token já trocado que reaparece revoga todas as sessões ativas do usuário; trocar ou criar workspace revoga o refresh token atual; job diário apaga tokens vencidos; claim `sid` liga o access token à sessão)
- **Onde:** `App/Identidade/AuthAppService.cs:55-91, 182-200`; `App/Identidade/FamiliaAppService.cs:117, 286, 421-435`
- **Problema:** tokens expirados/revogados nunca são apagados. Apresentar um token já rotacionado apenas devolve 401 — a cadeia (`SubstituidoPorTokenHash`) não é revogada. `CriarWorkspaceAsync` e `SelecionarFamiliaAtivaAsync` emitem novo refresh token sem revogar o atual.
- **Impacto:** tabela cresce indefinidamente; token roubado e usado antes da vítima continua válido para o atacante; cada troca de família deixa um token órfão válido por 30 dias (ver LOG-32).
- **Correção recomendada:** no refresh com token revogado que tenha sucessor, revogar todos os tokens ativos do usuário; revogar o token do cookie ao trocar/criar workspace; job diário apagando tokens expirados.

### SEG-26 — Família padrão é entregue ao primeiro login de qualquer conta Google
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (a família padrão só é entregue ao e-mail de `Identidade:FamiliaPadraoEmailDono`; sem ele, ninguém a recebe)
- **Onde:** `App/Identidade/AuthAppService.cs:141-154`; `App/Identidade/IdentidadeOptions.cs:7-11`
- **Problema:** se `Identidade:FamiliaPadraoId` estiver configurado e a família não tiver membros, o primeiro usuário a logar vira administrador dela com todo o histórico.
- **Impacto:** a janela existe enquanto a família padrão está sem membros (deploy inicial, restore de banco, ou após o dono pedir esquecimento caso SEG-09 passe a remover a participação). O valor em produção não foi verificado.
- **Correção recomendada:** condicionar a um e-mail configurado (`Identidade:FamiliaPadraoEmailDono`) ou remover a configuração de produção.

### SEG-27 — QR de pareamento da bridge WhatsApp disponível para qualquer usuário autenticado
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #261 (papel Administrador, recusa de API key e limite de requisições; a lista `WhatsappBridge:EmailsAdministradores` restringe aos administradores da instalação — sem ela configurada, qualquer administrador de família ainda lê o QR)
- **Onde:** `Api/Controllers/PerfilWhatsappController.cs:94-100`; `Infra/FinanceAI/WhatsappOutboundService.cs:51-70`
- **Problema:** a bridge é única para a instalação; `GET /api/v1/perfil/whatsapp/qr` repassa o QR sem checar papel nem workspace, sem rate limit, e aceita API key.
- **Impacto:** enquanto a bridge estiver despareada, qualquer conta Google recém-criada pode parear o próprio WhatsApp como "número do bot" e receber as mensagens dos usuários.
- **Correção recomendada:** restringir a um administrador da instalação (lista em configuração) e bloquear `auth_method=api_key`.

### SEG-28 — Webhook de importação aceito sem assinatura em ambiente que não se chame "Production"
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (sem segredo, o webhook só é aceito em Development e Testing)
- **Onde:** `Api/Filters/ValidateWebhookSignatureAttribute.cs:39-50`
- **Problema:** com `Whatsapp:WebhookSecret` vazio, o filtro só rejeita se `IsProduction()`. Um ambiente "Staging" exposto aceita o webhook anônimo, que grava arquivo e dispara extração por LLM.
- **Impacto:** latente hoje (o Dockerfile fixa `Production`); aparece ao subir um segundo ambiente.
- **Correção recomendada:** inverter a condição para `!(IsDevelopment() || IsEnvironment("Testing"))`.

### SEG-29 — Metade dos controllers não tem rate limit; não há limitador global
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (`GlobalLimiter` particionado pela mesma chave com o limite Relaxed, exceto health; política `Upload` nos uploads de PDF e extrato; 429 com `Retry-After` e `ApiErrorResponse`)
- **Onde:** `Api/Program.cs:80-97` (sem `GlobalLimiter`); sem `[EnableRateLimiting]`: `Cartoes`, `ComprasPlanejadas`, `Conciliacoes`, `ConciliacoesFatura`, `ContasBancarias`, `ContasGerenciais`, `Dashboard`, `Faturas`, `Fechamentos`, `FormasPagamento`, `Movimentacoes`, `Orcamentos`, `PerfilWhatsapp`, `Pessoas`, `Recorrencias`, `Bootstrap`, `Whatsapp`
- **Problema:** a política só vale onde o atributo foi lembrado. Ficam de fora endpoints caros: upload + parsing de PDF (`ConciliacoesFaturaController.cs:14-24`, `FaturasController.cs:97-118`), upload de extrato (`ConciliacoesController.cs:14-27`), dashboards e `POST /recorrencias/gerar-ocorrencias`.
- **Impacto:** API key vazada ou loop no frontend martela o parsing de PDF (processo Python/OCR) sem freio.
- **Correção recomendada:** `options.GlobalLimiter` particionado pela mesma `GetPartitionKey` com o limite Relaxed; atributos só para casos mais restritos; política própria para uploads; 429 com `Retry-After` e `ApiErrorResponse`.

### SEG-30 — Gravação de entidade de tenant sem validar o workspace
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (entidade de tenant nova sem workspace recebe o corrente; se continuar vazia ou for de outro workspace, o `SaveChanges` lança)
- **Onde:** `Infra/Persistence/AppDbContext.cs:329-339`
- **Problema:** no `Added`, se `FamiliaId` está vazio e não há workspace corrente, a entidade é salva com `FamiliaId = Guid.Empty` em silêncio; não há checagem de que entidades Added/Modified/Deleted pertencem ao workspace corrente.
- **Impacto:** já aconteceu — a migration `20260909000100_RepairLegacyImportedItemWorkspace` existe para consertar itens gravados com `FamiliaId` zerado. Linhas assim ficam invisíveis para todos os tenants.
- **Correção recomendada:** em `PrepareAuditableEntities`, lançar se um `ITenantEntity` Added ficar com `FamiliaId` vazio ou diferente do workspace corrente. Pode revelar fluxos de job/webhook que hoje gravam sem workspace; rodar a suíte.

### SEG-31 — SSRF cego pelo endpoint de push
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #261 (só `https` e destino público, validado no cadastro, no envio e na conexão sobre o IP resolvido; sem lista de hosts de push conhecidos)
- **Onde:** `Infra/Alertas/WebPushService.cs:42,49`; `Domain/FinanceAI/PushSubscription.cs:22-23`
- **Problema:** o servidor faz POST na URL que o cliente cadastrou, sem exigir https nem restringir host.
- **Impacto:** usuário autenticado cadastra uma URL interna e o job diário dispara requisições para a rede interna. A resposta não volta ao atacante.
- **Correção recomendada:** aceitar apenas `https` e hosts de push conhecidos (`fcm.googleapis.com`, `*.push.services.mozilla.com`, `*.notify.windows.com`, `*.push.apple.com`).

### SEG-32 — Dockerfile roda como root, sem pin de imagem e com contexto de build largo
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (imagens fixadas por tag e digest; `/app/App_Data` e `/app/logs` com dono `$APP_UID` e `USER $APP_UID`; `.dockerignore` completo; sem `ENV TZ`, conforme INT-22. A imagem não foi construída localmente — conferir o primeiro deploy, principalmente a permissão de um volume montado)
- **Onde:** `Dockerfile:1,9` (tags flutuantes), `:29-36` (sem `USER`), `:2`; `.dockerignore:1-9`
- **Problema:** (a) o processo que recebe uploads e executa Python/Tesseract/pypdf sobre PDFs do usuário roda como root; (b) a aplicação grava em `/app/App_Data` no filesystem do container (ver ARQ-02); (c) `.dockerignore` não exclui `docs/`, `coverage-results/`, `TestResults/`, `contracts/`, `*.md`, `.github/` — não entram na imagem, mas são enviados no contexto.
- **Impacto:** uma falha em parser de PDF/imagem vira root no container.
- **Correção recomendada:** no estágio final, criar `/app/App_Data` com dono `$APP_UID` e `USER $APP_UID`; se houver volume montado, ajustar permissão e testar antes. Completar o `.dockerignore`. Definir `ENV TZ` (ver INT-22). Opcional: cache de pacotes no restore e `--no-restore` no publish.

### SEG-33 — Mensagens de erro internas devolvidas ao cliente e corpo de erro do provedor em log
- **Severidade:** BAIXO · **Status:** Corrigido no PR #261 (o evento de erro do SSE envia texto fixo com referência; o corpo de erro do provedor entra cortado no log)
- **Onde:** `Api/Controllers/AgenteController.cs:301-306`; `Infra/FinanceAI/AnthropicLlmClient.cs:54`; `Infra/FinanceAI/OpenAiCompatibleLlmClient.cs:56-58`
- **Problema:** o SSE de erro envia `ex.Message` cru; o corpo de erro do provedor é logado inteiro e colocado na exceção.
- **Impacto:** mensagens de EF/HTTP chegam ao navegador; com `BaseUrl` customizada, reforça SEG-07.
- **Correção recomendada:** mensagem genérica + ID de correlação; truncar o corpo logado.

### SEG-34 — HTML de e-mail de alerta sem escape
- **Severidade:** BAIXO · **Status:** Corrigido no PR #276
- **Onde:** `App/FinanceAI/AlertasEmailPushService.cs:175,238`
- **Problema:** `Descricao`, nome de categoria e de recebedor são interpolados no HTML sem `WebUtility.HtmlEncode`.
- **Impacto:** descrição importada com `<a href=...>` vira link ativo no e-mail de alerta.
- **Correção recomendada:** codificar todos os campos dinâmicos.

### SEG-35 — Detalhe da importação expõe caminho interno do arquivo; busca não escapa curingas
- **Severidade:** BAIXO · **Status:** Corrigido no PR #276 (`CaminhoArquivo` devolve só o nome do arquivo; `%`, `_` e `\` escapados na busca; `TextoBruto` cortado em 280 caracteres na listagem)
- **Onde:** `App/ImportacoesWhatsapp/ImportacaoWhatsappQueryService.cs:230, 35-39, 147`
- **Problema:** `CaminhoArquivo` (`App_Data/importacoes-whatsapp/...`) vai na resposta; `%`/`_` digitados na busca funcionam como curinga; a listagem devolve `TextoBruto` inteiro por linha.
- **Impacto:** exposição de detalhe interno e respostas maiores que o necessário.
- **Correção recomendada:** remover o caminho do contrato (ou trocar por URL de download) e truncar o texto na listagem.

### SEG-36 — Mensagem de erro do Google repassada ao cliente e criação concorrente de usuário
- **Severidade:** BAIXO · **Status:** Corrigido no PR #276 (mensagem genérica com log; conflito de criação concorrente relê o usuário)
- **Onde:** `Infra/Identity/GoogleTokenValidator.cs:36`; `App/Identidade/AuthAppService.cs:23-30`
- **Problema:** `exception.Message` da biblioteca vai na resposta 401. Dois logins simultâneos do mesmo usuário novo inserem dois `Usuario` → violação do índice único → 500.
- **Impacto:** vazamento de detalhe interno; erro 500 em corrida de primeiro login.
- **Correção recomendada:** mensagem genérica + log; capturar `DbUpdateException` no login e reler o usuário.

### SEG-37 — Itens menores de hardening da API
- **Severidade:** BAIXO · **Status:** Parcial no PR #276 (correlation id limitado a 64 caracteres `[A-Za-z0-9-]`; um único HSTS; `UltimoUso` gravado no máximo uma vez por minuto, sem `Task.Run`; logout exige origem do próprio site; startup falha fora de Development/Testing sem `Cors:AllowedOrigins`. Falta: `AllowedHosts`, que depende dos hostnames de produção)
- **Onde e problema:**
  - `Api/Program.cs:187-198`: `X-Correlation-ID` do cliente aceito sem limite de tamanho/charset, gravado em log e devolvido.
  - `Api/Program.cs:259-264`: `UseHsts()` mais `Append` manual → `Strict-Transport-Security` duplicado.
  - `Api/Authentication/ApiKeyAuthenticationHandler.cs:87-104`: cada requisição com API key dispara `Task.Run` com escrita de `UltimoUso`, com `catch` vazio.
  - `Api/Controllers/AuthController.cs:43-52`: `logout` anônimo com cookie `SameSite=None` permite logout forçado via form cross-site.
  - `Api/appsettings.json:85`: `AllowedHosts: "*"`.
  - `Api/Extensions/AuthenticationServiceCollectionExtensions.cs:36-39`: `Cors:AllowedOrigins` vazio em produção cai em origens `localhost` com credenciais.
- **Impacto:** baixo individualmente; superfície desnecessária.
- **Correção recomendada:** limitar o correlation id a ~64 caracteres `[A-Za-z0-9-]`; manter só um HSTS; atualizar `UltimoUso` no máximo uma vez por minuto por chave; exigir header customizado ou checar `Origin` no logout; falhar o startup fora de Development se CORS estiver vazio.

### SEG-38 — Detalhes menores de infraestrutura
- **Severidade:** BAIXO · **Status:** Parcial no PR #276 (connection string pelo `NpgsqlConnectionStringBuilder` com porta padrão, unescape e `sslmode` da URL, sem `Trust Server Certificate`; circuit breaker próprio do cliente compatível; mensagem do Google genérica e `email_verified`; contenção de caminho no extrator e no armazenamento; OCR com concorrência limitada; regex do final do cartão aceita os formatos comuns; handlers não logam descrição e valor. Retenção no PR #281: a limpeza diária apaga, por `IFileStorage.RemoverAsync`, o arquivo das importações com mais de `RetencaoDados:ArquivosImportacaoDias` (padrão 90) e limpa `CaminhoArquivo`; ligada por padrão. Usa o `IFileStorage` do PR #280: no provedor padrão (PostgreSQL) `BancoImportFileStorage.RemoverAsync` apaga a linha de `arquivos_armazenados` pela chave `banco:{id}` gravada em `CaminhoArquivo`, sem depender do workspace; caminhos antigos de `App_Data` só têm o `CaminhoArquivo` limpo. O PR também registra o `LimpezaPeriodicaService`, que não estava no contêiner, então a limpeza diária falhava sempre)
- **Onde e problema:**
  - `Infra/DependencyInjection.cs:269`: `Trust Server Certificate=true` fixo; `uri.Port` vira `-1` se a URL não trouxer porta; usuário não passa por `UnescapeDataString`.
  - `Infra/DependencyInjection.cs:214-216`: o cliente compatível compartilha o circuit breaker do outro provedor; nenhum dos dois define timeout.
  - `Infra/Identity/GoogleTokenValidator.cs:36`: devolve `exception.Message` ao cliente e não checa `EmailVerified` (ver SEG-22, SEG-36).
  - `Infra/ImportacoesWhatsapp/DefaultDocumentExtractor.cs:44-49`: aceita caminho absoluto sem contenção (hoje não explorável; único chamador em `ImportacaoWhatsappProcessamentoService.cs:151-155`).
  - `Infra/ImportacoesWhatsapp/LocalImportFileStorage.cs:46-49`: nome `".."` ou vazio vira caminho de diretório → 500; não há exclusão, arquivos acumulam para sempre.
  - `Infra/ImportacoesWhatsapp/BradescoPdfFaturaReader.cs:11,75`: semáforo estático global segura todas as leituras de PDF durante o OCR (até 3 min por página).
  - `Infra/ImportacoesWhatsapp/CardInvoiceTextNormalizer.cs:763` + `:64-66`: `CardEndingRegex` (`\d{4}$`) casa qualquer token terminado em 4 dígitos; o "final do cartão" pode sair como o ano de uma data (não confirmado com fatura real).
  - `Infra/Events/Handlers/*.cs`: logam descrição e valor de cada conta em nível Information.
- **Impacto:** baixo individualmente.
- **Correção recomendada:** ajustes pontuais; usar o `ResolveSafePath` do storage de anexos no extrator.

---

## 4. Integridade de dados e regras financeiras

### INT-01 — Migrations de dedup apagam compras legítimas de cartão (perda irreversível)
- **Severidade:** CRÍTICO · **Status:** Parcial — PR #247 neutraliza as migrations; no PR #275, `FixDuplicateImportAndUniqueIndex` deixa de apagar duplicatas (só marca a chave) e um teste falha se qualquer migration tiver `DELETE`/`TRUNCATE` em lançamentos ou cadastros. Pendente, fora do código: apurar o dano em produção comparando backup anterior a 2026-11-09 (o dono vai apagar os lançamentos de produção)
- **Onde:** `Infra/Migrations/20261109180000_CleanAdditionalPayerDuplicatesAndBackfill.cs:22-71` e `:75-130`; `Infra/Migrations/20261109200000_AggressiveDedup.cs:26-170`; `Infra/Migrations/20261110120000_UltraAggressiveDedup.cs:20-155`
- **Problema:** três critérios apagam `contas_pagar` (mais rateios e `contas_receber` de reembolso do grupo) que não são duplicatas: (1) toda conta com `CartaoId`, sem `ChaveSerieImportacaoCartao` e com `GrupoPagadoresId` cujo grupo não tenha membro com chave — exatamente o formato de uma compra de cartão lançada manualmente e dividida entre pagadores (`ContaPagarCriacaoService.cs:138-150`); (2) qualquer par com mesmo cartão, vencimento, descrição, data de compra, valor, parcela e pagador; (3) o mesmo, ignorando a descrição. O código de leitura afirma o contrário como regra (`BradescoPdfFaturaReader.cs:93-94`, `invoice_image.py:20-21`).
- **Impacto:** fatura com iFood R$ 30,00 e Uber R$ 30,00, à vista, mesmo pagador → sobra um; o passo final recalcula `faturas_cartao.ValorTotal` e a fatura fica R$ 30 menor, sem rastro (DELETE em SQL bruto não passa pela auditoria). Como `MigrationStartupService.cs:40` roda `MigrateAsync` no boot, provavelmente já rodou em produção e roda de novo em banco novo ou restaurado de backup antigo. **O banco de produção não foi verificado**: o tamanho do dano real depende dos dados que existiam em 09–10/11.
- **Correção recomendada:** (a) conferir o dano comparando um backup anterior a 2026-11-09 com o estado atual e reconciliar as faturas afetadas com os PDFs; (b) esvaziar o `Up` dessas três migrations (mantendo id/Designer) ou restringi-las a duplicatas provadas pela chave de importação; (c) limpeza de dados passa a ser script manual revisado, não migration de boot.

### INT-02 — Parser CSV de fatura multiplica por 100 valores com ponto decimal (reproduzido)
- **Severidade:** CRÍTICO · **Status:** Corrigido (PR #250; consolidado no PR #256) — o formato é decidido pelo último separador; a regra ficou em `ValorMonetarioParser`, usado por CSV, OFX e PDF de fatura e pelo extrato da conciliação, com asserts de valor em `CsvFaturaParserTests` e `ValorMonetarioParserTests`. A consulta em produção por itens importados com valor fora do padrão não foi feita por código
- **Onde:** `App/Financeiro/Importacao/CsvFaturaParser.cs:140-151`; teste que mascara: `tests/ControleFinanceiro.Application.Tests/Financeiro/Importacao/CsvFaturaParserTests.cs:38-50`
- **Problema:** `TryParseValor` tenta primeiro `pt-BR` com `NumberStyles.Any`. Em pt-BR o ponto é separador de milhar e o .NET não valida o tamanho dos grupos; o fallback `InvariantCulture` nunca é alcançado.
- **Impacto:** reproduzido com script isolado: `35.90 → 3590`, `1234.56 → 123456`, `12,50 → 12.50` (ok). CSV com `2026-06-01,Compra,100.00` gera despesa de R$ 10.000,00 na fatura. O teste `Parse_DeveIgnorarCreditosEValoresInvalidos` usa `100.00` mas só verifica a descrição.
- **Correção recomendada:** decidir o formato pelo último separador (seguido de exatamente 2 dígitos = decimal) e parsear com a cultura correspondente; asserts de valor nos testes. Rodar consulta em produção por itens `Origem = Importacao` com valor fora do padrão. O mesmo tipo de erro aparece em LOG-09 e INT-42.

### INT-03 — Recorrência identifica ocorrência por data exata e gera duplicatas a cada ciclo do worker
- **Severidade:** CRÍTICO (um relatório classificou como ALTO) · **Status:** Corrigido (PR #250) — `RegraRecorrencia.CalcularDatasPendentes` passou a identificar a ocorrência por (ano, mês), o que vale para o ramo não-cartão de Contas a Pagar e para Contas a Receber (as consultas de existentes não filtram status, então canceladas/liquidadas contam). O reforço por coluna `CompetenciaRecorrencia` + índice único parcial não foi feito: a corrida entre gerações simultâneas continua aberta em INT-09
- **Onde:** `Domain/Financeiro/RegraRecorrencia.cs:126-140`; `App/Financeiro/ContasPagar/ContaPagarRecorrenciaService.cs:249` (gatilhos em `:55-66,83,153-175`); `App/Financeiro/ContasReceber/ContaReceberRecorrenciaService.cs:150-155,171-176`; `Api/BackgroundServices/RecorrenciaMensalWorker.cs:9,22-23`
- **Problema:** `CalcularDatasPendentes` só considera existente a ocorrência cuja `DataVencimento` é exatamente a data calculada pela regra. O ramo de cartão já usa identidade por mês (`ContaPagarRecorrenciaService.cs:237-245`); o ramo não-cartão e todo o Contas a Receber não.
- **Impacto:** (a) usuário edita o vencimento de uma ocorrência (dia 10 → 15): no próximo ciclo (startup e a cada 4h) nasce outra conta no mesmo mês; (b) `AtualizarAsync`/`AlterarFuturasAsync` com novo `DiaOrdemMensal`/`TipoDia`: o worker gera uma segunda série de até 6 meses; (c) `Recorrencia.DataInicio` no mesmo mês da conta de origem com dia diferente: duplicata já no primeiro mês; (d) corrigir o calendário de feriados (INT-25) muda as datas de "dia útil" e duplica ocorrências já geradas. Não foi verificado se a UI impede editar o vencimento de uma ocorrência.
- **Correção recomendada:** identidade por (ano, mês) também no ramo não-cartão e em ContaReceber (incluindo canceladas/liquidadas); reforçar com coluna `CompetenciaRecorrencia` + índice único parcial `(RegraRecorrenciaId, CompetenciaRecorrencia)`. Migration + limpeza de duplicatas existentes; ajustar `RegraRecorrenciaTests`.

### INT-04 — Parcelamento com desconto, juros ou multa lança exceção em muitas combinações de valor
- **Severidade:** ALTO · **Status:** Corrigido (PR #256) — o líquido de cada parcela passa a ser derivado dos componentes distribuídos; a soma fecha no total. O espalhamento do resto (INT-26) continua aberto
- **Onde:** `Domain/Financeiro/ContaPagar.cs:240-244, 258-259, 355-359, 370-371, 736, 770`; `Domain/Financeiro/ContaReceber.cs:182-186, 200-201, 431, 467`; `Domain/Financeiro/ParcelamentoHelper.cs:12-20`
- **Problema:** `CriarParcelas`/`CriarParcelasCartao` distribuem original, desconto, juros, multa e líquido separadamente, com o resto na última parcela. Os rateios são calculados sobre o líquido distribuído, mas `DefinirCampos` recalcula o líquido da parcela pelos componentes; os dois divergem em centavos e `ValidarRateios` lança.
- **Impacto:** R$ 1.200,00 em 12x com desconto de R$ 50,00 → 95,84 vs 95,83 → exceção. Em simulação aritmética com 15 mil combinações aleatórias com desconto ou juros, cerca de 37% falharam (simulação da lógica, não execução do código). Os testes só cobrem desconto/juros = 0 (`ContaPagarTests.cs:21-22, 57-58`).
- **Correção recomendada:** distribuir só os componentes e derivar o líquido da parcela deles (`liq[i] = o[i] − d[i] + j[i] + m[i]`), usando esse valor para os rateios.

### INT-05 — Compra parcelada no cartão no fim do mês coloca duas parcelas na mesma fatura e pula a seguinte
- **Severidade:** ALTO · **Status:** Corrigido (PR #256) — competência calculada uma vez e somada em meses (`FaturaCartaoCompetencia.CalcularParcela`); vencimento truncado em mês curto volta ao dia do cartão nos meses seguintes (`AvancarVencimento`). A liquidação por `DataEmissao` foi tratada em INT-06
- **Onde:** `Domain/Financeiro/ContaPagar.cs:367-369`; `Domain/Financeiro/FaturaCartaoCompetencia.cs:20-24`
- **Problema:** a competência de cada parcela é recalculada a partir da data da compra + N meses; `AddMonths` trunca o dia em meses curtos e a data truncada pode cair antes do fechamento.
- **Impacto:** cartão fecha dia 29 (ou 30/31), compra em 30/01/2026 em 3x: parcela 1 → fevereiro; parcela 2 (28/02) → fevereiro de novo; parcela 3 → abril. Fevereiro com duas parcelas, março sem nenhuma.
- **Correção recomendada:** calcular a competência só da primeira parcela e somar meses à competência, derivando fechamento e vencimento com `CriarDataSegura`.

### INT-06 — Competência da compra de cartão é derivada por fórmulas diferentes em cada caso de uso
- **Severidade:** ALTO · **Status:** Corrigido no PR #275 — a fonte única é o `DataVencimento` gravado na compra (definido na criação pela data da compra e pelo cartão): todos os casos de uso que selecionam itens de uma fatura (sincronização, listagem, pagar/estornar pela fatura e pela conta gerada, bloqueio de fatura fechada) usam `ItensDaFatura`, sobre `FaturaCartaoCompetencia.CalcularPorDataVencimento`. Não foi criada coluna de competência: ela seria uma segunda cópia do que o vencimento já determina
- **Onde:** `Domain/Financeiro/ContaPagar.cs:319, 366-369, 59, 637-650`; `App/Financeiro/ContasPagar/ContaPagarLiquidacaoService.cs:112-114,156-158` (por `DataEmissao`) versus `App/Financeiro/Faturas/FaturaCartaoAppService.cs:331-336,522-527,555-558,739-742` e `ContaPagarLiquidacaoService.cs:327-328` (por `DataVencimento`)
- **Problema:** a qual fatura a compra pertence é reinferido em cada caso de uso, com entradas diferentes. Sincronização, listagem, pagar e estornar pela tela da fatura usam `CalcularPorDataVencimento`; liquidar/estornar pela conta gerada no fechamento usa `Calcular(DataEmissao)`. `FaturaCartaoId` existe mas não é preenchido na criação da compra.
- **Impacto:** compra com `ForcarProximaFatura`, com `DataCompra` diferente de `DataEmissao`, importada com vencimento explícito, ou parcela cuja emissão foi sobrescrita pela edição em grupo (INT-31): ao liquidar a conta "Fatura X — 2026-06", o item fica `EM_FATURA` dentro de uma fatura Paga, ou um item de outra competência é marcado Liquidado. O estorno tem o mesmo desvio.
- **Correção recomendada:** paliativo: um único método "itens da fatura (cartão, competência)" baseado em `DataVencimento` usado nos quatro pontos. Definitivo: o agregado guarda a competência (ou `FaturaCartaoId`) na criação e todos os casos de uso filtram por esse campo (migration + backfill).

### INT-07 — Importação de fatura só deduplica contra itens importados
- **Severidade:** ALTO · **Status:** Corrigido no PR #266 (preview e confirmação cruzam com contas já lançadas no cartão por valor, parcela e data da compra ±1 dia, um-para-um, e não importam a possível duplicata por padrão — `ImportarMesmoSeDuplicata` força; itens de competência com fatura Fechada/Paga não são importados. Não feito: unificar a chave entre PDF e CSV/OFX — o cruzamento por valor/data cobre o caso entre formatos)
- **Onde:** `App/Financeiro/Importacao/ImportacaoFaturaService.cs:70-76,163-169,192-232`; chave em `App/Financeiro/Importacao/CsvFaturaParser.cs:79-85`
- **Problema:** a única checagem é `ChaveSerieImportacaoCartao` igual; não há cruzamento com ContasPagar do mesmo cartão sem chave. A chave do PDF inclui `|FATURA:...|PARCELA:` e a do CSV/OFX não. A importação não passa por `ValidarCriacaoOuAtualizacaoAsync`: aceita item em competência de fatura Fechada/Paga.
- **Impacto:** quem lança compras durante o mês (ou tem assinatura recorrente de cartão, ou parcelas futuras) e importa a fatura no fechamento passa a ter cada compra duas vezes e o total da fatura dobra — candidato mais provável ao incidente de faturas infladas. Em fatura já paga, o `ValorTotal` muda (`FaturaCartaoAppService.cs:599-602`) e a movimentação de pagamento fica com o valor antigo. Hipótese não confirmada: em CSV/OFX, se o banco repete a data da compra original em cada parcela, as parcelas 2..N caem todas na fatura do mês da compra (`:192-193`).
- **Correção recomendada:** no preview, marcar como "possível duplicata" o item que casa com ContaPagar existente do mesmo cartão por (valor, data de compra ±1 dia) e não importar por padrão; bloquear itens de fatura Fechada/Paga; unificar a chave entre formatos. Se o fluxo de `App/Conciliacao` for o oficial, considerar aposentar este endpoint.

### INT-08 — Criação de conta não é atômica e valida vínculo depois do commit
- **Severidade:** ALTO · **Status:** Corrigido (PR #268 e PR #275) — criação atômica com validação do vínculo antes de gravar (PR #268); no PR #275, `POST /contas-pagar` e `POST /contas-receber` aceitam o cabeçalho `Idempotency-Key` (até 100 caracteres): a chave é gravada na mesma transação da conta e o reenvio ou o duplo clique devolve a conta já criada
- **Onde:** `App/Financeiro/ContasPagar/ContaPagarCriacaoService.cs:90-96,164-168,174-188`; `App/Financeiro/ContasReceber/ContaReceberCriacaoService.cs:77-85,143-148,154-168`; `App/Financeiro/ContasPagar/ContaPagarRecorrenciaService.cs:121-128`
- **Problema:** sequência `SaveChanges` (conta + regra) → `GerarPorRegraAsync` (outro `SaveChanges`) → vínculo de origem (terceiro `SaveChanges`, onde se valida se `ContaVinculadaOrigemId` existe). Sem transação e sem chave de idempotência no POST.
- **Impacto:** `ContaVinculadaOrigemId` inválido → 400, mas a conta já foi gravada; o reenvio cria a segunda. Falha em `GerarPorRegraAsync` → no reenvio existem duas regras ativas gerando ocorrências duplicadas todo mês. Duplo clique também duplica.
- **Correção recomendada:** validar o vínculo antes do primeiro `SaveChanges`, envolver criação + geração + vínculo em `IAtomicOperation` e aceitar `Idempotency-Key` (ou id gerado pelo cliente) nos POSTs de criação.

### INT-09 — Geração de recorrência sem proteção de concorrência
- **Severidade:** ALTO · **Status:** Corrigido no PR #267 — `ContaPagar`/`ContaReceber` ganharam `CompetenciaRecorrencia` (1º dia do mês do vencimento, preenchida só para `Origem = Recorrencia` com regra) e índice único parcial `(RegraRecorrenciaId, CompetenciaRecorrencia) WHERE CompetenciaRecorrencia IS NOT NULL`. A violação do índice na gravação da geração é tratada como "já gerado" (`ViolacaoDeUnicidade`): o change tracker é limpo e a geração retorna 0. A migration preenche a competência das ocorrências existentes; se um mês já tinha duplicata, só a mais antiga recebe a competência (nada é apagado). `ContaReceberRecorrenciaService.GerarOcorrenciasAsync` passou a usar o mesmo caminho de `GerarPorRegraAsync`
- **Onde:** `App/Financeiro/ContasPagar/ContaPagarRecorrenciaService.cs:203-260`; `App/Financeiro/ContasReceber/ContaReceberRecorrenciaService.cs:139-188`; `App/Financeiro/Recorrencias/RecorrenciaAppService.cs:209-237`; índice não único em `Infra/Persistence/Configurations/ContaPagarConfiguration.cs:50`
- **Problema:** lê existentes, calcula pendentes e insere, sem lock nem índice único. `RegraRecorrencia` não está em `TiposComConcorrencia` (`AppDbContext.cs:236-242`).
- **Impacto:** duplo clique em "Retomar"/"Gerar ocorrências", worker junto com uma dessas ações ou duas instâncias durante deploy: ambas inserem os mesmos meses. Em recorrência de cartão, vai direto para o total das faturas futuras.
- **Correção recomendada:** o índice único parcial de INT-03 resolve; tratar a violação como "já gerado".

### INT-10 — "Remover da fatura" apaga fisicamente ocorrência recorrente, que o worker recria
- **Severidade:** ALTO · **Status:** Corrigido no PR #267 — conta com `RegraRecorrenciaId` (origem ou ocorrência) não é mais excluída: `ContaPagar.RemoverDaFatura()` cancela a conta e marca `RemovidaDaFatura`, e as movimentações dela são canceladas. Como a linha continua existindo, o mês conta como gerado e o worker não recria; a conta de origem continua lá, então a regra segue em `ListarAsync`/`ObterAsync` e pode ser pausada/encerrada. Itens removidos saem da lista e do total da fatura. Contas sem regra continuam sendo excluídas como antes
- **Onde:** `App/Financeiro/ContasPagar/ContaPagarLiquidacaoService.cs:251-317`; `App/Financeiro/ContasPagar/ContaPagarRecorrenciaService.cs:230-245`; `App/Financeiro/Recorrencias/RecorrenciaAppService.cs:153-168,260-267`
- **Problema:** `RemoverDaFaturaAsync` faz `RemoveRange`. A geração de cartão considera tratado apenas o mês que tem linha existente, então o mês removido volta a ser pendente.
- **Impacto:** assinatura removida reaparece em até 4h e o total da fatura sobe de novo. Se a removida for a conta de origem, a regra some de `ListarAsync`/`ObterAsync` mas continua ativa e gerando, sem tela para pausar.
- **Correção recomendada:** para conta com `RegraRecorrenciaId`, cancelar em vez de excluir (ou exigir pausar/encerrar a regra); listar recorrências a partir de `RegrasRecorrencia` com left join.

### INT-11 — Rateios não são persistidos quando a liquidação ou o cancelamento parcial altera o valor da conta
- **Severidade:** ALTO · **Status:** Corrigido no PR #267 — `ContaPagarLiquidacaoService` e `ContaReceberLiquidacaoService` chamam `SincronizarRateiosContaAsync` quando a liquidação ("atualizar valor" ou "cancelar valor restante") ou o cancelamento de conta Parcial muda `ValorLiquido`. O sincronizador também remove rateios locais pendentes da conta que saíram da lista, para não duplicar quando é chamado mais de uma vez na mesma gravação
- **Onde:** `App/Financeiro/ContasPagar/ContaPagarLiquidacaoService.cs:57-58,73-74,180-181`; `App/Financeiro/ContasReceber/ContaReceberLiquidacaoService.cs:52-53,64-65,124-125`; `Infra/Persistence/Configurations/ContaPagarConfiguration.cs:46` (`Ignore(Rateios)`)
- **Problema:** `AtualizarValorLiquido(valor, novosRateios)` troca a lista em memória, mas `Rateios` é ignorado pelo EF e só `SincronizarRateiosContaAsync` grava. Esse método não é chamado para a própria conta liquidada.
- **Impacto:** conta de R$ 100 (rateio 60/40) liquidada por R$ 120 com "atualizar valor": conta passa a 120, rateios no banco continuam 60/40. Orçamento e relatórios por conta gerencial divergem do valor pago. Idem para "cancelar valor restante" e cancelar conta Parcial.
- **Correção recomendada:** chamar `helper.SincronizarRateiosContaAsync(conta, ct)` após cada `AtualizarValorLiquido` nesses três pontos de cada serviço.

### INT-12 — OFX de fatura: pagamento da fatura e transferências entram como despesa
- **Severidade:** ALTO · **Status:** Corrigido no PR #266 (`PAYMENT`/`XFER`/`CREDIT` ignorados; lançamento positivo é descartado quando o arquivo usa sinal negativo para débito. Continua não validado com arquivo real de banco)
- **Onde:** `App/Financeiro/Importacao/OfxFaturaParser.cs:64-79`
- **Problema:** aceita `TRNTYPE` `PAYMENT` e `XFER` e aplica `Math.Abs` no valor, sem olhar o sinal.
- **Impacto:** o pagamento da fatura anterior é importado como compra no valor da fatura anterior. Não validado com arquivo real de banco.
- **Correção recomendada:** importar apenas débitos e descartar `PAYMENT`/`XFER`/`CREDIT`; cobrir com teste.

### INT-13 — Aprovação de importação WhatsApp não é atômica nem idempotente (duplica compras)
- **Severidade:** ALTO · **Status:** Corrigido (PRs #256, #266 e PR #275) — no PR #275, `AprovarRevisao` recusa importação já confirmada e a aprovação recusa importação que já gerou lançamentos antes de materializar qualquer coisa; tudo roda numa transação serializável
- **Onde:** `App/ImportacoesWhatsapp/ImportacaoWhatsappAprovacaoService.cs:38-61, 129-158` (`SaveChanges` em 152, 631, 673); `Domain/ImportacoesWhatsapp/ImportacaoWhatsapp.cs:139-154`
- **Problema:** (a) as contas são gravadas antes de `importacao.AprovarRevisao()`, sem transação; (b) `AprovarRevisao()` não rejeita importação já `Confirmado` e `AprovarImportacaoAsync` não verifica `ImportacaoJaPossuiGeracaoFinanceiraAsync`.
- **Impacto:** (1) importação com um item ainda `Sugerido`: as contas dos confirmados são gravadas, depois vem 400 "Revise todos os itens"; ao aprovar de novo, as compras avulsas são criadas pela segunda vez. (2) Duplo clique/retry duplica compras avulsas (só há dedupe contra `Origem == Manual`, linhas 428-436). (3) Falha no meio deixa estado parcial.
- **Correção recomendada:** validar o estado antes de materializar, fazer `AprovarRevisao` lançar se já confirmada e envolver aprovar/completar/reabrir em `atomic.ExecutarAsync`.

### INT-14 — Reabrir/completar fechamento de importação apaga contas liquidadas e suas movimentações
- **Severidade:** ALTO · **Status:** Corrigido no PR #266 (reabrir/completar recusam com erro de negócio quando há conta liquidada/parcial, movimentação ativa ou fatura paga, pedindo o estorno antes; as duas operações passaram a rodar em transação única. As contas ainda são excluídas, e não canceladas, quando não há pagamento)
- **Onde:** `App/ImportacoesWhatsapp/ImportacaoWhatsappSharedHelper.cs:34-58`; `App/ImportacoesWhatsapp/ImportacaoWhatsappAprovacaoService.cs:93-97` e `114-117`
- **Problema:** `RemoverGeracaoFinanceiraDaImportacaoAsync` remove fisicamente todas as `ContaPagar` com `OrigemImportacaoWhatsappId == id` — inclusive a conta consolidada da fatura e contas `Liquidada` — junto com movimentações e rateios, sem validar status, fatura fechada/paga, vínculo de conciliação, anexos ou reembolsos.
- **Impacto:** fatura importada em março e paga em abril; em maio o usuário clica "reabrir" → pagamento e movimentação bancária somem e o saldo realizado muda retroativamente, sem aviso. Também remove parcelas futuras; importações posteriores que as pularam por "já existe" (linhas 250-258) ficam sem a conta.
- **Correção recomendada:** bloquear a reabertura se houver conta liquidada/fatura paga (pedindo estorno antes) ou preservar as liquidadas; cancelar em vez de deletar.

### INT-15 — `FaturaCartao.ValorTotal` é atualizado com três semânticas diferentes na conciliação de fatura
- **Severidade:** ALTO · **Status:** Corrigido no PR #267 — regra única no domínio: `FaturaCartao.CalcularTotal(valores dos itens)` (soma arredondada dos `ValorLiquido` das compras da competência; créditos/estornos negativos são aceitos e o total pode ser ≤ 0), usada por `AtualizarDadosGerados` e `RecalcularTotal` (fatura Paga mantém o total). `AtualizarValorTotal` foi removido; o upload do PDF não sobrescreve mais o total (fica só em `Conciliacao.TotalDocumento`), `Vincular` não soma delta e `Criar` vincula a fatura a todas as contas da parcela (todos os pagadores) e deixa o total para o sincronizador. Pagar fatura com total ≤ 0 é recusado e fechar só cria a conta consolidada se o total for positivo
- **Onde:** `App/Conciliacao/ConciliacaoFaturaAppService.cs:58-60` e `173`; `App/Conciliacao/CriarItemFaturaAppService.cs:105` e `128-130`; referência: `App/Financeiro/Faturas/FaturaCartaoAppService.cs:544-601`; `Domain/Financeiro/FaturaCartao.cs:62-75`
- **Problema:** no upload do PDF o total vira o do documento; em `Vincular` soma-se um delta sobre o valor corrente; em `Criar` o total vira a soma apenas das contas com `FaturaCartaoId == faturaId`; e `SincronizarFaturasAsync` recalcula como soma de todas as compras do cartão na competência.
- **Impacto:** (1) fatura de R$ 3.000; o usuário cria a primeira compra faltante (R$ 50) → `ValorTotal` passa a R$ 50 até o próximo `Sincronizar`; (2) se existir a conta consolidada da fatura (criada pela aprovação WhatsApp, `AprovacaoService:575-601`), ela entra na soma e o total praticamente dobra; (3) com vários pagadores só a conta do primeiro recebe o vínculo (linha 105); (4) se o primeiro item criado for um estorno, a soma é ≤ 0 e `AtualizarValorTotal` lança; (5) ajustar 100 → 105 em `Vincular` soma +5 sobre um total que já incluía os 105.
- **Correção recomendada:** uma única função de recálculo (a regra do `Sincronizar`) chamada nos três pontos; guardar o total do PDF só em `Conciliacao.TotalDocumento`; vincular a fatura a todas as contas criadas.

### INT-16 — Dashboards contam a mesma despesa de cartão mais de uma vez
- **Severidade:** ALTO · **Status:** Corrigido no PR #267 — critério único em `DespesaCartao.NaoEhContaConsolidadaDeFatura` (`CartaoId != null || FaturaCartaoId == null`): a despesa de cartão é contada pelas compras; a conta consolidada da fatura fica fora de todas as somas, séries e projeções (resumo, fluxo, contas gerenciais, responsáveis, comparativo mensal, anomalias e central de previsão, via `SemContaConsolidadaDeFatura()`/`ContasPagarSemDuplicarFatura()`). Central de previsão e projeção do fluxo de caixa só consideram itens importados não `Materializada`. As listas de vencidas/a vencer do resumo continuam mostrando a conta da fatura (são listagem, não soma; as compras `EmFatura` já ficam de fora). Limite: pagamento parcial da conta consolidada não é abatido das projeções baseadas nas compras
- **Onde:** `App/Dashboard/DashboardDbHelpers.cs:117-148` e `207-230`; `DashboardContasGerenciaisService.cs:26,64,104`; `DashboardResponsavelService.cs:22-33`; `DashboardComparativoMensalService.cs:34-47`; `DashboardCentralPrevisaoService.cs:118-130`; `DashboardFluxoCaixaService.cs:89-96`; `DashboardHelpers.cs:109-146`
- **Problema:** só Resumo e Fluxo usam `ContasPagarSemDuplicarFatura()`. Os demais somam `ContasPagar` cruas, que incluem as compras do cartão e a conta consolidada da fatura (`CartaoId == null`, `FaturaCartaoId` preenchido). No fluxo WhatsApp essa conta ainda carrega rateios agregados (`AprovacaoService:555-598`).
- **Impacto:** contas gerenciais: fatura de R$ 2.000 aparece como R$ 4.000; por responsável e comparativo mensal: qualquer fatura com conta consolidada dobra o total; central de previsão: lista as contas e, de novo, todos os `ItemImportadoWhatsapp` confirmados (sem checar `Materializada`); fluxo de caixa futuro: `ProjetarComprasImportadas` projeta parcelas/recorrências que a aprovação já materializou (`AprovacaoService:240-296, 305-364`) → saída futura em dobro.
- **Correção recomendada:** um único critério de "não duplicar fatura" em todas as consultas; filtrar `!Materializada` na central e nas projeções, ou eliminar a projeção a partir de itens importados. Muda números exibidos.

### INT-17 — Ferramenta `gerenciar_fatura` paga/estorna fatura sem movimentação bancária e sem liquidar os itens
- **Severidade:** ALTO · **Status:** Corrigido no PR #269 (`gerenciar_fatura` virou operação guiada que delega ao `FaturaCartaoAppService`: pagar gera a saída bancária e liquida os itens; estornar cancela a saída e devolve os itens)
- **Onde:** `App/FinanceAI/Tools/GerenciarFaturaTool.cs:66-99` (pagar em `:78`; estornar em `:88-92`); comparação com `App/Financeiro/Faturas/FaturaCartaoAppService.cs:292-389` e `:476-537`
- **Problema:** a ferramenta chama só `fatura.Pagar(...)` e `SaveChanges`. O serviço real sincroniza faturas, bloqueia pagamento duplicado e fatura sem itens, liquida cada compra, liquida a conta da fatura e cria a `MovimentacaoFinanceira`. No estorno, a ferramenta só chama `fatura.ReabrirPagamento()`.
- **Impacto:** "paga a fatura de junho pela conta X": a fatura fica "Paga", mas o saldo não cai, as compras continuam "Em fatura" e a conta da fatura continua pendente. Estornar pelo agente uma fatura paga pela tela deixa a movimentação efetivada com a fatura reaberta.
- **Correção recomendada:** delegar para `FaturaCartaoAppService.PagarAsync/FecharAsync/ReabrirAsync/EstornarAsync`, idealmente como operação guiada com confirmação.

### INT-18 — Ferramenta `cancelar_lancamento` pula as regras do cancelamento real
- **Severidade:** ALTO · **Status:** Corrigido no PR #269 (`cancelar_lancamento` virou operação guiada que delega aos command services de contas a pagar/receber: parcial cancela só o restante, parcelas futuras, recorrência e compra planejada como na tela)
- **Onde:** `App/FinanceAI/Tools/CancelarLancamentoTool.cs:56-90` (`conta.Cancelar` em `:64` e `:82`); comparação com `App/Financeiro/ContasPagar/ContaPagarLiquidacaoService.cs:169-250`
- **Problema:** a ferramenta só troca o status. O serviço real bloqueia fatura fechada/paga, trata conta parcialmente paga, cancela a movimentação econômica, reverte a compra planejada de origem e cascateia parcelas futuras.
- **Impacto:** (a) conta com baixa parcial de R$ 300 em R$ 1.000 vira Cancelada (o domínio só impede se Liquidada, `Domain/Financeiro/ContaPagar.cs:607-615`) e as movimentações ficam órfãs no saldo; (b) compra em fatura fechada é cancelada e o total muda depois do fechamento; (c) cancelar a parcela 1 de 10 deixa as outras 9 ativas; (d) compra planejada de origem continua "comprada".
- **Correção recomendada:** delegar para `IContaPagarCommandService.CancelarAsync` e o equivalente de contas a receber.

### INT-19 — Ferramenta `alterar_lancamento` destrói rateio múltiplo, ignora data inválida e não respeita fatura fechada
- **Severidade:** ALTO · **Status:** Corrigido no PR #269 (`alterar_lancamento` virou operação guiada que delega ao `AtualizarAsync` da tela: rateio múltiplo preservado ou redistribuído na proporção, data inválida vira pergunta, compra em fatura fechada recusada)
- **Onde:** `App/FinanceAI/Tools/AlterarLancamentoTool.cs:65-117` (rateio único em `:81-89` e `:107`; data em `:78`; `GetValue<decimal>` em `:47`)
- **Problema:** reconstrói a conta com um único `RateioPlano` na primeira categoria, pelo valor total. `DateOnly.TryParse` falho mantém a data antiga e a resposta diz "alterada". Não há o bloqueio `BloquearSeFaturaFechadaOuPagaAsync`.
- **Impacto:** conta de R$ 500 rateada em duas categorias; "muda a descrição" → rateio vira R$ 500 na primeira. "Muda o vencimento para 31/02" responde sucesso mantendo a data. Compra em fatura fechada pode ter o valor alterado.
- **Correção recomendada:** delegar ao serviço de atualização da tela passando só os campos alterados; preservar rateios quando a categoria não vier e o valor não mudar; devolver erro para data não interpretável.

### INT-20 — Índice único global de CPF/CNPJ em tabela multi-tenant
- **Severidade:** ALTO · **Status:** Corrigido no PR #261 (índice único `(FamiliaId, CpfCnpj)` filtrado; a ferramenta `gerenciar_pessoa` valida o duplicado)
- **Onde:** `Infra/Persistence/Configurations/PessoaConfiguration.cs:40-42` (snapshot linhas 456-458); `App/Cadastros/Pessoas/PessoaAppService.cs:171-175` e `201-205`; `Infra/Repositories/PessoaRepository.cs:24`
- **Problema:** `HasIndex(CpfCnpj).IsUnique()` sem `FamiliaId`. A checagem de duplicidade roda com o filtro do tenant, mas o índice é global. O mesmo erro já foi corrigido para `ContaGerencial.Codigo` (migration `20260702180430`).
- **Impacto:** família B cadastra CNPJ que a família A já tem (concessionária, operadora, escola) → violação no `SaveChanges` → 500. Impede o uso normal e revela que outro tenant tem aquele documento.
- **Correção recomendada:** migration trocando o índice por `(FamiliaId, CpfCnpj)` único filtrado.

### INT-21 — Seis configurações EF nunca são aplicadas (índices únicos de dedup de alertas não existem)
- **Severidade:** ALTO · **Status:** Corrigido no PR #268 (`ApplyConfigurationsFromAssembly` e teste que falha se alguma `IEntityTypeConfiguration` não estiver refletida no modelo; as 6 configurações passaram a usar o nome atual das tabelas e `Anexo.Origem`/`AnexoVinculo.TipoEntidade` continuam inteiros, para não converter dados; `(UsuarioId, Endpoint)` de push virou único. Migration `AplicaConfiguracoesOrfasEDedupAlertas` remove duplicatas técnicas antes de criar os índices únicos)
- **Onde:** `Infra/Persistence/AppDbContext.cs:188-226` (lista manual de `ApplyConfiguration`); órfãs em `Infra/Persistence/Configurations/`: `AlertaDigitalEnviadoConfiguration`, `AlertaWhatsappEnviadoConfiguration`, `AnexoConfiguration`, `AnexoVinculoConfiguration`, `ConfiguracaoNotificacaoConfiguration`, `PushSubscriptionConfiguration`
- **Problema:** confirmado pelo snapshot: tabelas com nome por convenção, colunas `text` sem limite e nenhum dos índices declarados (dedup de alertas digitais e de WhatsApp, único `UsuarioId` em notificação, único `(AnexoId, TipoEntidade, EntidadeId)`, único `(UsuarioId, Endpoint)` em push, índice de `HashSha256`), além de conversões e cascade de `AnexoVinculo`. `Anexo.Origem` é persistido como inteiro, não string.
- **Impacto:** a idempotência dos alertas depende só do `AnyAsync` antes do `Add` (`AlertasEmailPushService.cs:246-257`, `AlertasVencimentoService.cs:188-198`): duas execuções concorrentes enviam alerta duplicado. Dois PUT simultâneos criam duas `ConfiguracaoNotificacao` e o `Single` seguinte quebra. Nenhum teste percebe (`AppDbContextModelTests` só verifica `MemoriaEstabelecimento` e `AuditTrailEntry`).
- **Correção recomendada:** `modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly)` e gerar migration, revisando o SQL: renomeia tabelas, converte `Origem` int→string e cria índices únicos que falham com duplicatas (ou ajustar `ToTable` das 6 classes para o nome atual). Adicionar teste de modelo que falha se existir `IEntityTypeConfiguration<>` não refletida no modelo.

### INT-22 — Datas de negócio tiradas do relógio do servidor (UTC): "hoje" vira amanhã entre 21h e 0h de Brasília
- **Severidade:** ALTO (classificado entre BAIXO e ALTO conforme a área) · **Status:** Corrigido no PR #264 (`DataReferencia.Hoje(IClock)` no SharedKernel, fuso `America/Sao_Paulo` com fallback `E. South America Standard Time`/UTC-3, usado em todos os pontos de negócio listados abaixo; domínio recebe a data em `Retomar(DateOnly hoje)` e `CriarParaFatura(..., dataEmissao)`; carimbos técnicos seguem em UTC. Ficam fora: o agendamento por hora dos jobs de alerta (LOG-23), `ENV TZ` no Dockerfile (desnecessário com o helper) e a projeção `EmFatura` nas contas recentes do resumo da pessoa)
- **Onde:**
  - Infra de execução: `Dockerfile:1-36` (sem `TZ`), `railway.toml` (sem variável).
  - Domínio: `Domain/Financeiro/RegraRecorrencia.cs:94` (`DateTime.Today`); `Domain/Financeiro/ContaPagar.cs:162` (`DateTime.UtcNow` em `CriarParaFatura`).
  - Application/Financeiro: `DateTime.Today` em `ContasPagar/ContaPagarCriacaoService.cs:77,147`, `ContaPagarSharedHelper.cs:303`, `ContaPagarQueryService.cs:150,192`, `ContasReceber/ContaReceberQueryService.cs:118,156`, `Status/AtualizacaoStatusContasService.cs:20`, `Status/TransicaoStatusFuturoService.cs:18`, `Faturas/FaturaCartaoAppService.cs:581`, `Recorrencias/RecorrenciaAppService.cs:215-246`; `DateTime.UtcNow` em `ContaPagarCriacaoService.cs:24`, `ContaPagarRecorrenciaService.cs:290`, `Planos/PlanoAppService.cs:116`.
  - Agente: `DateTime.UtcNow` em 20 arquivos de `App/FinanceAI/Tools/` (ex.: `GerenciarFaturaTool.cs:75`, `GerarRelatorioTool.cs`, `BuscarContasAPagarTool.cs`, `BuscarResumoMensalTool.cs`), além de `App/FinanceAI/FinanceInsightsService.cs`, `AlertasVencimentoService.cs`, `AlertasEmailPushService.cs`.
  - Dashboard e importações: `App/Dashboard/DashboardResumoService.cs:17`; `DashboardHelpers.cs:23,33`; `DashboardComparativoMensalService.cs:23`; `App/ImportacoesWhatsapp/ImportacaoWhatsappRevisaoService.cs:286,347`; `App/Conciliacao/CriarItemFaturaAppService.cs:118`.
  - Cadastros: `App/Cadastros/Pessoas/PessoaResumoFinanceiroService.cs:19, 64-65`.
  - Api: `Api/BackgroundServices/RecorrenciaMensalWorker.cs:23`; `Api/Controllers/RecorrenciasController.cs:61-62`.
- **Problema:** a imagem roda em UTC e o código usa três relógios (`DateTime.Today`, `DateTime.UtcNow`, `DateTime.Now`) como data corrente. O domínio não recebe a data por parâmetro, o que também impede teste determinístico. Já existe `DadosOperacao.Hoje(clock)` com fuso de Brasília (`App/FinanceAI/Agente/Operacoes/DadosOperacao.cs:13-15`), usado só nas operações novas do agente; `FechamentoMensalAppService` já usa `IClock`. As variáveis do Railway não foram verificadas; se `TZ` estiver definida lá, o efeito muda.
- **Impacto:** conta que vence hoje aparece como Vencida a partir das 21h; no último dia do mês à noite, parcelas e ocorrências do mês seguinte nascem `PENDENTE` em vez de `FUTURO`; "quanto gastei este mês?" às 22h do dia 30/06 responde sobre julho; "pagar fatura hoje" grava o dia seguinte; retomar recorrência em 31/01 às 22h não reativa a ocorrência de janeiro; fechar fatura às 22h cria a conta da fatura com emissão do dia seguinte; o mesmo lançamento criado pelo chat (Brasília) e pela tela (UTC) pode cair em datas diferentes. Em `PessoaResumoFinanceiroService`, além do fuso, a lista de contas recentes ignora `EmFaturaId` e mostra "Vencida" para compra em fatura, embora os totais (linhas 26-31) a excluam. Testes misturam `DateTime.UtcNow` (`DashboardControllerTests.cs:467,811,861,918`, `ConciliacaoFaturaTests.cs:285`) com código que usa `DateTime.Today`: passam no CI e ficam instáveis localmente depois das 21h.
- **Correção recomendada:** curto prazo: `ENV TZ=America/Sao_Paulo` no Dockerfile (validar com `date` no container). Correto: um único `Hoje()` em Brasília via `IClock`/`TimeProvider` em todos os pontos acima; no domínio, `Retomar(DateOnly hoje)` e `CriarParaFatura(..., DateOnly dataEmissao)`. Tratar `EmFatura` na projeção do resumo da pessoa. Jobs de alerta: ver LOG-23.

### INT-23 — Dia de fechamento 29–31 em mês curto inverte a regra da compra no dia do fechamento
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (a compra é comparada com o dia de fechamento efetivo do mês, `Min(diaFechamento, dias do mês)`, e o vencimento vai para o mês seguinte pelos dias configurados, não pelas datas truncadas)
- **Onde:** `Domain/Financeiro/FaturaCartaoCompetencia.cs:21, 26-33, 54`
- **Problema:** a comparação usa o dia configurado (`dataCompra.Day >= diaFechamento`), mas a data de fechamento usa o dia truncado.
- **Impacto:** fechamento dia 30, compra em 28/02 (fechamento efetivo) → entra na fatura de fevereiro; em qualquer outro mês iria para a seguinte. Fechamento 28 e vencimento 30: a fatura de fevereiro vence em 30/03, mesma data da de março, e `CalcularPorDataVencimento(30/03)` devolve só março (caso raro).
- **Correção recomendada:** comparar com o dia efetivo (`Math.Min(diaFechamento, DaysInMonth)`) e decidir "vencimento no mês seguinte" pelos dias configurados.

### INT-24 — `Plano.Atualizar` reescreve o saldo acumulado ao mudar o valor mensal
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (`Plano.TotalAportado` guarda o que foi aportado em cada parcela; `TotalAcumulado = TotalAportado − TotalRetirado`; a migration `IntegridadeFinanceira` faz o backfill com `ValorMensal × ParcelasPagas`; `Atualizar` recusa número de parcelas ≤ 0)
- **Onde:** `Domain/Financeiro/Plano.cs:35, 75-96`
- **Problema:** `TotalAcumulado = ValorMensal * ParcelasPagas − TotalRetirado` usa o valor mensal atual para parcelas já pagas. `Atualizar` não valida `numParcelas > 0`.
- **Impacto:** 5 parcelas pagas de R$ 100; editar para R$ 200 → acumulado vira R$ 1.000 e `RetirarDinheiro` libera dinheiro que não existe. Reduzir para R$ 50 com R$ 400 retirados → acumulado −150. `numParcelas = 0` deixa o plano "Concluído".
- **Correção recomendada:** guardar `TotalAportado` e somar em `AdiantarParcela`, ou bloquear a troca de valor com parcelas pagas; validar `numParcelas >= 1`.

### INT-25 — Calendário de dias úteis sem o feriado nacional de 20/11
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (20/11 é feriado nacional a partir de 2024)
- **Onde:** `Domain/Financeiro/CalendarioBrasil.cs:5-15`
- **Problema:** falta Consciência Negra (feriado nacional desde a Lei 14.759/2023).
- **Impacto:** recorrência "N-ésimo dia útil" em novembro sai um dia útil adiantada.
- **Correção recomendada:** adicionar "20-11" **depois** de INT-03, senão as ocorrências de novembro já geradas ganham duplicata.

### INT-26 — `ParcelamentoHelper` e `RateioPlano`: bordas que quebram e validação contornável
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (`Distribuir` espalha o resto de centavo em centavo nas últimas parcelas, com o sinal certo; `DistribuirRateios` usa `CreateSigned`, ignora rateio zerado e trata total zero; `RateioPlano` só nasce pelas fábricas)
- **Onde:** `Domain/Financeiro/ParcelamentoHelper.cs:12-20, 31-51`; `Domain/Financeiro/RateioPlano.cs:3-18`; `App/Financeiro/ContasPagar/ContaPagarSharedHelper.cs:370`; `App/Financeiro/ContasReceber/ContaReceberSharedHelper.cs:109`; `App/Conciliacao/ConciliacaoFaturaAppService.cs:278`
- **Problema:** todo o resto vai para a última parcela; valor menor que n centavos gera parcelas de 0,00 e `DefinirCampos` lança. `DistribuirRateios` usa `RateioPlano.Create` (exige valor > 0): crédito parcelado em cartão (permitido por `ContaPagar.cs:762`) lança. `RateioPlano` tem construtor público e a Application usa `new RateioPlano(...)` em três pontos, pulando validação e arredondamento.
- **Impacto:** rateios [99,99 ; 0,01] em 3x → exceção. Crédito de −R$ 300 em 3x no cartão → exceção.
- **Correção recomendada:** espalhar o resto um centavo por parcela; `CreateSigned` em `DistribuirRateios`; trocar os três `new` pelas fábricas.

### INT-27 — Importação CSV/OFX falha com 500 quando o arquivo tem duas compras idênticas
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (o contador de ocorrências da chave vale para todos os formatos e a confirmação registra cada chave gravada; duas compras idênticas no CSV/OFX entram as duas)
- **Onde:** `App/Financeiro/Importacao/ImportacaoFaturaService.cs:57-63,231`; índice único em `Infra/Persistence/Configurations/ContaPagarConfiguration.cs:60-62`
- **Problema:** o sufixo `-2` da chave e o `existentesSet.Add` só acontecem com `DataVencimentoFatura` (PDF). Em CSV/OFX dois itens iguais recebem a mesma chave.
- **Impacto:** duas corridas de R$ 12,00 no mesmo dia → violação do índice único; a importação inteira falha.
- **Correção recomendada:** aplicar o contador de ocorrências a todos os formatos.

### INT-28 — Conta a pagar gerada no fechamento da fatura fica solta em relação à fatura
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (a conta da fatura — `FaturaCartaoId` sem `CartaoId` — só é paga pelo valor integral, não é editada nem cancelada diretamente; quando uma compra muda numa fatura Fechada, a sincronização atualiza o valor da conta ainda não paga)
- **Onde:** `App/Financeiro/Faturas/FaturaCartaoAppService.cs:416-429,599-602`; `App/Financeiro/ContasPagar/ContaPagarLiquidacaoService.cs:47-105`; `App/Financeiro/ContasPagar/ContaPagarRecorrenciaService.cs:28-33`
- **Problema:** (a) a conta nasce com o `ValorTotal` do momento; a sincronização atualiza a fatura fechada, mas não a conta; (b) liquidar R$ 500 de uma fatura de R$ 2.000 deixa a conta `PARCIAL` e mesmo assim marca a fatura como Paga e todos os itens como Liquidados; (c) editar ou cancelar essa conta pelos endpoints comuns não tem guarda.
- **Impacto:** fatura "Paga" com saída bancária menor que o total; conta e fatura com valores diferentes.
- **Correção recomendada:** para conta com `FaturaCartaoId` e sem `CartaoId`, exigir liquidação integral, bloquear edição/cancelamento direto e atualizar o valor quando o total mudar.

### INT-29 — Fechamento mensal não trava o período e conta cartão em dobro
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (o total de despesas do fechamento conta a compra, não a conta consolidada da fatura; compra `EM_FATURA` é pendência; com o mês fechado, incluir, editar, liquidar, estornar, cancelar ou excluir conta a pagar/receber que vence nele é recusado na gravação — vale para tela, importação, agente e worker — até reabrir o mês)
- **Onde:** `App/Financeiro/Fechamentos/FechamentoMensalAppService.cs:63-73`; nenhum serviço de `Financeiro/` consulta `FechamentosMensais`
- **Problema:** `totalDespesas` soma todas as ContasPagar com vencimento no mês, incluindo as compras de cartão e a conta da fatura. Depois de fechado, criar, editar, liquidar, estornar e cancelar continuam liberados. `EM_FATURA` não entra em pendentes nem bloqueia.
- **Impacto:** mês com R$ 3.000 no cartão e fatura vencendo no mesmo mês mostra R$ 6.000. Os totais gravados ficam desatualizados sem aviso. A regra não está documentada em nenhum sentido.
- **Correção recomendada:** excluir do total as contas com `FaturaCartaoId` e sem `CartaoId` (ou o inverso); adicionar guarda de "competência fechada" nos comandos.

### INT-30 — Criação com múltiplos pagadores ignora recorrência, cartão e compra planejada, e quebra com desconto/juros
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (com vários pagadores: recorrência é recusada; compra no cartão usa as parcelas de cartão e fica `EM_FATURA`; compra planejada é marcada; desconto, juros e multa são distribuídos por pagador; `ValoresPorPagador` precisa fechar o valor original com o mesmo sinal; liquidação automática vale para todas as contas)
- **Onde:** `App/Financeiro/ContasPagar/ContaPagarCriacaoService.cs:102-172`; `App/Financeiro/ContasReceber/ContaReceberCriacaoService.cs:91-152`
- **Problema:** recorrência é validada mas a regra nunca é criada (`:146`); com forma cartão usa `CriarParcelas` com `PENDENTE` em vez de `CriarParcelasCartao`; `OrigemCompraPlanejadaId` não marca a compra planejada; `ValorDesconto / n` não arredonda e, com desconto/juros/multa, `ValidarRateios` lança `ArgumentException` não tratada; `ValoresPorPagador` não é conferido contra `ValorOriginal`; liquidação automática só para o primeiro pagador (`:158-162`).
- **Impacto:** R$ 100 com R$ 10 de desconto e 3 pagadores → 500. Compra no cartão dividida entre 2 pessoas → item fantasma na fatura (entra na soma, some da listagem e não pode ser liquidado: `ContaPagarLiquidacaoService.cs:40-41`).
- **Correção recomendada:** reutilizar o fluxo simples por pagador (com `ParcelamentoHelper.Distribuir`), validar a soma de `ValoresPorPagador` e rejeitar explicitamente recorrência nesse modo se não for suportada.

### INT-31 — Edição propagada às parcelas sobrescreve descrição, emissão e valor de cada parcela
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (a propagação ao grupo copia só os campos comuns e o rateio proporcional; descrição, emissão, vencimento, valores e data da compra de cada parcela são mantidos)
- **Onde:** `App/Financeiro/ContasPagar/ContaPagarRecorrenciaService.cs:98-119`; `App/Financeiro/ContasPagar/ContaPagarSharedHelper.cs:268-282`
- **Problema:** para cada parcela futura aplica o mesmo request, mudando só `DataVencimento`. A propagação é automática sempre que a conta editada é a parcela 1.
- **Impacto:** editar a observação da parcela 1/10 faz todas as abertas se chamarem "… 1/10", com a mesma emissão/compra e o mesmo `ValorOriginal` (a última perde o ajuste de centavos). A emissão igualada alimenta INT-06.
- **Correção recomendada:** propagar apenas campos compartilhados (recebedor, pagador, forma, rateio proporcional, observação).

### INT-32 — Pagamento parcial aceita valor acima do saldo
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (com pagamento parcial registrado, a nova liquidação não passa do saldo restante — pagar e receber)
- **Onde:** `App/Financeiro/ContasPagar/ContaPagarLiquidacaoService.cs:49,69,85`; `App/Financeiro/ContasReceber/ContaReceberLiquidacaoService.cs:42,60,72`
- **Problema:** o excesso só é verificado contra o `ValorLiquido` total, não contra o saldo restante.
- **Impacto:** conta de 100 com 50 já pagos; nova liquidação de 80 → Liquidada com 130 em movimentações.
- **Correção recomendada:** rejeitar `ValorLiquidacao > ValorLiquido − saldoJaLiquidado` quando já houver parcial.

### INT-33 — Editar conta redefine o status
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (a edição mantém o status atual, exceto compra no cartão que não esteja parcial, que fica `EM_FATURA`)
- **Onde:** `App/Financeiro/ContasPagar/ContaPagarSharedHelper.cs:272-273`; `App/Financeiro/ContasReceber/ContaReceberSharedHelper.cs:347`
- **Problema:** ContaPagar volta para `PENDENTE` qualquer status que não seja `FUTURO` (inclusive `PARCIAL` e `VENCIDA`); ContaReceber força `PENDENTE` sempre.
- **Impacto:** conta `PARCIAL` editada perde o status e o "valor pago" some da listagem. Em ContaReceber, `AlterarFuturasAsync` transforma todas as `FUTURO` em `PENDENTE`, inflando o total pendente.
- **Correção recomendada:** preservar o status na edição, trocando apenas entre `EM_FATURA` e `PENDENTE` quando o cartão muda.

### INT-34 — Adiantar parcela de plano em duplo clique gera duas contas a pagar
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (`Plano` entrou no controle de concorrência otimista; a segunda gravação do mesmo plano falha)
- **Onde:** `App/Financeiro/Planos/PlanoAppService.cs:97-150`
- **Problema:** `Plano` não tem token de concorrência; duas requisições leem `ParcelasPagas = N`, ambas gravam N+1 e cada uma insere uma ContaPagar.
- **Impacto:** contador avança 1, duas contas idênticas.
- **Correção recomendada:** incluir `Plano` em `TiposComConcorrencia` ou índice único por (plano, número da parcela).

### INT-35 — Dedupe contra lançamento manual descarta compras legítimas repetidas
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (cada lançamento manual é aproveitado uma vez só — por item, gravado em `ContaPagarAproveitadaId` — e não volta a ser usado por outra importação)
- **Onde:** `App/ImportacoesWhatsapp/ImportacaoWhatsappAprovacaoService.cs:373-379, 419-437`
- **Problema:** `ExisteCompraManualCorrespondenteAsync` só pergunta se existe alguma conta manual do cartão com o mesmo valor em ±3 dias; não consome o match nem compara descrição.
- **Impacto:** dois cafés de R$ 12,00 nos dias 10 e 11 e um único lançamento manual → os dois itens são pulados, a fatura fica R$ 12,00 a menor, sem aviso; o item pulado continua "Confirmado" sem conta vinculada.
- **Correção recomendada:** carregar os candidatos manuais uma vez e consumi-los 1:1; registrar no item o vínculo com a conta aproveitada.

### INT-36 — Regex de parcela interpreta datas na descrição como "parcela X de Y"
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (o campo `Parcela` informado vale primeiro; na descrição só conta o marcador `PARC`/`PARCELA` ou o sufixo no fim da linha que não seja o dia/mês da data identificada)
- **Onde:** `App/ImportacoesWhatsapp/ImportacaoWhatsappSuggestionPayload.cs:49-72, 196`
- **Problema:** quando `Parcela` vem vazio, o regex `\d{1,2}/\d{1,2}` roda sobre a descrição; qualquer `dd/mm` com dd ≤ mm é aceito como parcelamento.
- **Impacto:** "PAG*LOJA 03/12" → parcela 3 de 12: a aprovação cria 10 contas futuras e a chave de série/aprendizado muda. O mesmo regex alimenta "Previsto/Não previsto" e as projeções do dashboard. (Problema análogo no domínio: CC-02.)
- **Correção recomendada:** só inferir parcelamento com marcador explícito ("PARC", "PARCELA", sufixo no fim da linha) ou confiar apenas no campo `parcela` do extrator.

### INT-37 — `GerarContaReceber` cria conta a receber nova a cada confirmação e nunca a remove
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (reconfirmar ou rejeitar o item remove a conta a receber gerada antes; se ela já foi recebida, a operação é recusada; reprocessar faz o mesmo)
- **Onde:** `App/ImportacoesWhatsapp/ImportacaoWhatsappRevisaoService.cs:42, 58-78, 284-314`; `App/ImportacoesWhatsapp/ImportacaoWhatsappSharedHelper.cs:34-58`
- **Problema:** adiciona uma `ContaReceber` sempre que `GerarContaReceber` é true, inclusive ao reconfirmar item já confirmado. Rejeitar, reabrir ou reprocessar não remove a anterior; `RemoverGeracaoFinanceira` só trata `ContasPagar`.
- **Impacto:** confirmar com "gerar receber", corrigir a categoria e salvar de novo → duas contas a receber de mesmo valor.
- **Correção recomendada:** ao reconfirmar/rejeitar/reabrir, cancelar ou remover a anterior se ainda pendente; idealmente gerar o receber só na aprovação.

### INT-38 — Criar item da fatura: `ValoresPorPagador` não é validado e violação de unicidade vira "sucesso"
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (`ValoresPorPagador` precisa fechar o valor do item com o mesmo sinal; na violação de unicidade só responde sucesso se o item já estiver conciliado)
- **Onde:** `App/Conciliacao/CriarItemFaturaAppService.cs:19-27, 79-81, 135-137`
- **Problema:** os valores por pagador não são conferidos contra `item.Valor` nem quanto ao sinal. Qualquer `DbUpdateException` com SqlState 23505 retorna `true`, embora a transação tenha sido revertida.
- **Impacto:** `[10, 10]` para um item de R$ 100 cria contas somando R$ 20. Uma colisão diferente da pretendida responde 200 sem ter criado a conta.
- **Correção recomendada:** validar soma/sinal; no catch, reconsultar o item e só retornar `true` se estiver `Conciliado`.

### INT-39 — Ferramenta `confirmar_importacao_fatura_cartao` ignora itens inválidos em silêncio e escolhe categoria/recebedor por LIKE sem ordem
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (cartão, conta gerencial — só folhas de despesa — e recebedor são resolvidos pelo `ReferenciaResolver`; nome ambíguo devolve erro com as candidatas; itens inválidos e a gravação pelo `ImportacaoFaturaService` já vinham do PR #266)
- **Onde:** `App/FinanceAI/Tools/ConfirmarImportacaoFaturaCartaoTool.cs:86-89,127-130,172-199,220-224`
- **Problema:** itens sem data/valor válidos caem em `continue` e a resposta é `sucesso`. Categoria é `LIKE %nome%` com `FirstOrDefault` sem `OrderBy` (pode pegar conta sintética); recebedor usa LIKE sem escape. `ContaPagar.Criar` é chamado direto com `EmFatura`, sem as validações do serviço de criação.
- **Impacto:** de 40 itens, 5 com data em formato inesperado somem e a resposta diz "35 criados". "Casa" casa com "Casa - Reforma" ou "Casamento" de forma não determinística.
- **Correção recomendada:** devolver itens rejeitados com motivo; resolver categoria/recebedor com o `ReferenciaResolver`; criar via serviço de criação.

### INT-40 — Mensagem do WhatsApp pode ser processada duas vezes
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (o id da mensagem é gravado em `whatsapp_mensagens_recebidas`, com índice único, antes de processar; a entrega repetida é ignorada; se o processamento falha, o registro é removido para o reenvio funcionar)
- **Onde:** `App/FinanceAI/WhatsappMensagemService.cs:36-44`; `Infra/Persistence/Configurations/AiMensagemConfiguration.cs:26` (índice não único)
- **Problema:** a checagem de `ExternalMessageId` roda no início, mas o ID só é gravado com a conversa, depois de todo o processamento. Retornos antecipados nunca gravam o ID.
- **Impacto:** o bridge reenvia o webhook por timeout enquanto a primeira entrega processa: dois lançamentos e duas respostas.
- **Correção recomendada:** gravar "mensagem recebida" com índice único em `ExternalMessageId` antes de processar e tratar a violação como duplicata.

### INT-41 — Conversa e auditoria de chamadas de ferramenta só são gravadas no fim do turno
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (se o turno falha depois de alguma ferramenta executada, a mensagem do usuário, um registro de interrupção e as chamadas são gravados juntos antes de propagar o erro — mesmo instante, sem depender de LOG-28; no fallback de `DbUpdateException` as chamadas não gravadas ficam no log)
- **Onde:** `App/FinanceAI/FinanceAgentService.cs:134,271-301`
- **Problema:** se a chamada ao modelo falhar na rodada N, as escritas das rodadas anteriores já estão no banco, mas a mensagem do usuário e os registros `AiToolCall` se perdem. No fallback de `DbUpdateException` as chamadas são descartadas.
- **Impacto:** lançamento criado na rodada 2, erro 503 na rodada 3: o usuário repete o pedido e duplica; não há rastro de que o agente gravou algo.
- **Correção recomendada:** persistir a mensagem do usuário no início e cada chamada logo após a execução (ou salvar em `finally`). Depende de LOG-28.

### INT-42 — Valores no formato `123.45` são lidos como 12345 nas sugestões de importação
- **Severidade:** MÉDIO · **Status:** Corrigido (PR #256) — os dois pontos usam `ValorMonetarioParser`
- **Onde:** `Infra/ImportacoesWhatsapp/HeuristicImportSuggestionService.cs:157` (regex `:169`); `Infra/ImportacoesWhatsapp/CardInvoiceTextNormalizer.cs:736` (regex `:769`)
- **Problema:** as regex aceitam `\d+\.\d{2}`, mas a normalização remove todos os pontos antes de trocar vírgula por ponto.
- **Impacto:** "pix recebido 150.00" → sugestão de 15.000,00; valor original em USD "12.34" numa fatura → 1234. Passa por revisão humana, mas nasce 100× maior.
- **Correção recomendada:** se o texto não tem vírgula e casa `^\-?\d+\.\d{2}$`, parse invariante direto; senão seguir o caminho pt-BR.

### INT-43 — Hierarquia de contas gerenciais: tipo dos filhos não é propagado e conta com lançamentos pode virar conta-pai
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (conta com subcontas não muda de tipo; conta com rateios não pode virar conta-pai)
- **Onde:** `App/Cadastros/ContasGerenciais/ContaGerencialAppService.cs:291-330, 394-448`
- **Problema:** (a) o tipo do filho é herdado só quando o filho é salvo; alterar o tipo (ou o pai) de uma conta com filhos não atualiza os descendentes; (b) `ValidarHierarquiaAsync` só checa existência e ciclo — nada impede escolher como pai uma conta que já tem rateios.
- **Impacto:** (a) filhos Despesa sob pai Receita distorcem DRE/orçamento; (b) "Mercado › Feira" transforma "Mercado" em conta-pai; os rateios antigos ficam numa conta não lançável e editar essas contas passa a falhar em `App/Common/Validation/ContaGerencialLancamentoValidator.cs:115-125`.
- **Correção recomendada:** bloquear mudança de tipo com filhos (ou propagar) e bloquear `ContaPaiId` apontando para conta com rateios.

### INT-44 — Código da conta gerencial é regenerado a cada edição sem código e em formato diferente do seed
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #275 (edição sem código mantém o atual; código gerado sem zero à esquerda, no formato do plano padrão; código repetido é 400)
- **Onde:** `App/Cadastros/ContasGerenciais/ContaGerencialAppService.cs:308, 340-392`; `App/Cadastros/ContasGerenciais/ContasGerenciaisPadraoSeedService.cs:67-73`
- **Problema:** em `AtualizarAsync`, `Codigo` vazio é recalculado como maior irmão + 1. O formato gerado é `"00"` enquanto o seed usa `1`, `2.1`, `2.10.4`.
- **Impacto:** editar a descrição de "1.1.2" sem reenviar o código a transforma em "1.1.04". Conta raiz nova vira "03" ao lado de "1" e "2". Código duplicado informado manualmente cai no índice único → 500 em vez de 400.
- **Correção recomendada:** manter o código atual quando não informado; gerar sem zero à esquerda; validar duplicidade antes de salvar.

### INT-45 — Arredondamento inconsistente
- **Severidade:** BAIXO · **Status:** Corrigido no PR #275 (`CalculoFinanceiro.Arredondar` com `AwayFromZero` em fechamento e investimento; o líquido é calculado dos componentes já arredondados)
- **Onde:** `Domain/Financeiro/FechamentoMensal.cs:48-52, 94-98`; `Domain/Financeiro/Investimento.cs:82-83, 122, 133`; `Domain/Financeiro/ContaPagar.cs:732-736`; `Domain/Financeiro/ContaReceber.cs:427-431`
- **Problema:** `decimal.Round(x, 2)` sem modo usa arredondamento bancário, enquanto o resto usa AwayFromZero. Em `DefinirCampos`, os componentes são arredondados um a um, mas o líquido é calculado dos valores brutos.
- **Impacto:** investimento de 10,005 vira 10,00 em vez de 10,01. Só acontece se a API aceitar mais de 2 casas.
- **Correção recomendada:** helper único `Arredondar(decimal)` e calcular o líquido dos componentes já arredondados.

### INT-46 — Riscos residuais das migrations de dados em banco novo/restaurado
- **Severidade:** BAIXO · **Status:** Corrigido no PR #275 (`FixDuplicateImportAndUniqueIndex` não apaga mais nada em banco novo/restaurado: a duplicata pela chave só ganha um sufixo na chave e fica para revisão; sem recálculo de faturas; o índice único passa a se chamar `UX_contas_pagar_chave_importacao_cartao` no modelo e no banco — a migration `IntegridadeFinanceira` remove as formas truncadas do nome antigo. O item (2), backfill de chave, saiu junto com a migration esvaziada no PR #247)
- **Onde:** `Infra/Migrations/20261109120000_FixDuplicateImportAndUniqueIndex.cs:66-93`, `:98-107`, `:117-120`; `…CleanAdditionalPayerDuplicatesAndBackfill.cs:134-145`; `…AggressiveDedup.cs:174-184`
- **Problema:** (1) os DELETE não tratam `movimentacoes_financeiras` nem `compras_planejadas` (FK Restrict): duplicata já liquidada aborta a migration e a API não sobe; (2) o backfill da chave pode gerar chave repetida, violando o índice único; (3) o recálculo de `ValorTotal` atinge todas as faturas, inclusive pagas, e não zera as que ficaram sem contas; (4) o índice único é criado por SQL com nome de 86 caracteres, truncado pelo Postgres para 63 de forma diferente do nome que o EF calcula.
- **Impacto:** falha de boot em banco restaurado; futuro `DropIndex`/`RenameIndex` do EF não acha o índice.
- **Correção recomendada:** resolvido junto com INT-01; para o índice, `HasDatabaseName` curto.

---

## 5. Lógica/bugs

### LOG-01 — Parser OFX da conciliação bancária rejeita qualquer arquivo com quebras de linha (reproduzido)
- **Severidade:** ALTO · **Status:** Corrigido no PR #266 (leitor único `OfxTransacoesReader`, bloco a bloco, usado pela fatura e pela conciliação; aceita SGML multilinha, XML indentado e `&` cru; respeita `CHARSET:1252`/encoding do XML e cai para Windows-1252 quando o arquivo não é UTF-8 válido)
- **Onde:** `App/Conciliacao/ConciliacaoAppService.cs:168-175`
- **Problema:** o regex `<(\w+)>([^<]+)(?=<(?!/\1))` foi feito para fechar tags-folha do SGML, mas `[^<]+` também casa o `\n` depois de tags agregadoras; o resultado é XML inválido, `XDocument.Parse` falha, o `catch` devolve `[]` e o usuário recebe "Nenhuma transacao encontrada no arquivo".
- **Impacto:** regex reproduzido em script com OFX SGML típico (uma tag por linha): saída inválida. O mesmo ocorre com OFX 2.x indentado. O único teste (`tests/ControleFinanceiro.Api.Tests/Financeiro/ConciliacaoBancariaCompatibilidadeTests.cs:13`) usa OFX em uma linha só. Além disso, um `&` cru em `<MEMO>` derruba o arquivo, e a leitura é sempre UTF-8 (linha 161), quando OFX de banco brasileiro costuma vir em Windows-1252.
- **Correção recomendada:** abandonar a conversão para XML e reutilizar a abordagem de `App/Financeiro/Importacao/OfxFaturaParser.cs` (regex por bloco `<STMTTRN>`); detectar `CHARSET:1252`/`ENCODING` no cabeçalho; teste com OFX multi-linha real.

### LOG-02 — Score de sugestão da conciliação bancária ignora o sinal: débitos nunca casam
- **Severidade:** ALTO · **Status:** Corrigido no PR #266 (valor absoluto, `Tipo` compatível com o sinal e atribuição gulosa sem repetir movimentação)
- **Onde:** `App/Conciliacao/ConciliacaoAppService.cs:137-157` (e `121-135`)
- **Problema:** `ItemConciliacao.Valor` vem com sinal (débito negativo), mas `MovimentacaoFinanceira.Valor` é sempre > 0 (`Domain/Financeiro/MovimentacaoFinanceira.cs:41,50`) e a direção está em `Tipo`. `item.Valor == mov.Valor` nunca é verdadeiro para débito.
- **Impacto:** extrato com `-150.00` e saída de 150,00 no mesmo dia: score 0,5 < 0,6 → sem sugestão. Para saídas, tudo depende do LLM. No sentido inverso, um crédito de +150 casa com uma saída de 150. A mesma movimentação pode ser sugerida para vários itens.
- **Correção recomendada:** comparar `Math.Abs(item.Valor)` com `mov.Valor` e exigir `Tipo` compatível com o sinal; atribuição gulosa por score removendo a movimentação já usada.

### LOG-03 — Chave de LLM da família some a cada redeploy e o usuário recebe resposta do dublê de teste
- **Severidade:** ALTO · **Status:** Corrigido no PR #268 (chaves do Data Protection no PostgreSQL via `PersistKeysToDbContext`, tabela `DataProtectionKeys`, nome de aplicação fixo; sem chave utilizável o `ResolvingLlmClient` lança `LlmUnavailableException` com orientação para recadastrar, e o `FakeLlmClient` saiu do assembly de produção. Chaves gravadas antes do deploy continuam ilegíveis e precisam ser recadastradas uma vez. `FakeTranscricaoService` segue como fallback de transcrição, ver LIM-C30)
- **Onde:** `Infra/DependencyInjection.cs:210` (`AddDataProtection()` sem persistência); `Infra/FinanceAI/LlmApiKeyProtector.cs:11-16,37-43`; `App/FinanceAI/LlmEffectiveOptionsResolver.cs:43-64`; `Infra/FinanceAI/ResolvingLlmClient.cs:24-25,43-47`
- **Problema:** as chaves do Data Protection ficam no disco do container. Após um deploy, `Unprotect` falha, a chave vira `""` e `ResolvingLlmClient` cai no `FakeLlmClient`, que é um dublê de teste compilado em produção.
- **Impacto:** família com provedor e chave próprios: após qualquer deploy, toda pergunta no chat/WhatsApp devolve literalmente "Resposta padrão do FakeLlmClient." e a leitura de imagem devolve `{"sucesso": false}`, sem erro visível. O mesmo acontece com `Enabled=false` ou chave vazia. (Um relatório condiciona a perda das chaves à ausência de volume no Railway, não verificada; ver ARQ-02.)
- **Correção recomendada:** persistir as chaves do Data Protection no PostgreSQL (`PersistKeysToDbContext`) ou em volume; trocar o fallback por `LlmUnavailableException` com mensagem orientando a recadastrar; mover `FakeLlmClient` para o projeto de testes.

### LOG-04 — Esquecimento LGPD falha a partir do segundo usuário (índice único em `GoogleSubject`)
- **Severidade:** ALTO · **Status:** Corrigido no PR #268 (`GoogleSubject` anonimizado recebe `removido-{Id}`, único por usuário)
- **Onde:** `App/Privacidade/PrivacidadeAppService.cs:27`; `Domain/Identidade/Usuario.cs:78`; `Infra/Persistence/Configurations/IdentidadeConfigurations.cs:19-20` (snapshot linha 2579)
- **Problema:** todo usuário anonimizado recebe `GoogleSubject = ""`, e a coluna tem índice único sem filtro.
- **Impacto:** o segundo pedido de exclusão viola o índice → 500 e nada é anonimizado. Não há tratamento de `DbUpdateException` na API.
- **Correção recomendada:** gravar valor único (`$"removido-{Id:N}"`) ou tornar a coluna anulável com índice filtrado.

### LOG-05 — Regras de negócio e "não encontrado" viram 500 genérico
- **Severidade:** ALTO · **Status:** Corrigido nos PRs #251 (domínio/aplicação: `InvalidOperationException`/`ArgumentException` → 422 `BUSINESS_RULE`, `KeyNotFoundException` → 404) e #268 (`UnauthorizedAccessException` da aplicação → 401 e violação de índice único do PostgreSQL → 409 `CONFLICT`). O corpo segue o `ApiErrorResponse` do contrato, não `ProblemDetails`
- **Onde:** `Api/Middleware/ExceptionHandlingMiddleware.cs:29-103`; origens: `App/Financeiro/Fechamentos/FechamentoMensalAppService.cs:25,44,54,104`, `App/Financeiro/Recorrencias/RecorrenciaAppService.cs:196,213,242`, `App/Privacidade/PrivacidadeAppService.cs:16,19`; domínio com 58 `throw new InvalidOperationException` (ex.: `Domain/Financeiro/Investimento.cs:120,128`, `FechamentoMensal.cs:38,61,85`)
- **Problema:** o middleware só traduz `AuthenticationFailedException`, `FaturaIndisponivelException`, `ApplicationValidationException`, `DbUpdateConcurrencyException` e `LlmUnavailableException`. Domínio e Application lançam `ArgumentException` (161), `InvalidOperationException` (106), `KeyNotFoundException` (4) e `UnauthorizedAccessException` (3); `FechamentoMensalAppService`, `RecorrenciaAppService`, `InvestimentoAppService` e `PlanoAppService` não têm `catch`.
- **Impacto:** fechar mês com pendências → 500 em vez de 422 com o motivo; pausar recorrência inexistente → 500 em vez de 404; encerrar investimento já encerrado → 500. O log enche de `LogError` para fluxo normal.
- **Correção recomendada:** `DomainException`/`BusinessRuleException` no SharedKernel mapeada para 422; `KeyNotFoundException` → 404; `UnauthorizedAccessException` → 401/403. Passo imediato: tratar os serviços citados.

### LOG-06 — Web Push nunca entrega: criptografia não segue a RFC 8291
- **Severidade:** ALTO · **Status:** Corrigido no PR #268 (envio pela biblioteca `Lib.Net.Http.WebPush` 3.3.1: `aes128gcm` da RFC 8291 e VAPID; teste decifra o corpo como o navegador. 404/410 devolvem `InscricaoExpirada` e o job desativa a inscrição. Chaves VAPID no formato usual: ponto público de 65 bytes e escalar privado de 32 bytes, em base64url)
- **Onde:** `Infra/Alertas/WebPushService.cs:73-123`, `:137-150`, `:168-171`
- **Problema:** (1) `ImportSubjectPublicKeyInfo(p256dhBytes)` (`:84`) espera DER/SPKI, mas o `p256dh` do navegador é o ponto bruto de 65 bytes; (2) `DeriveKeyMaterial` (`:87`) devolve SHA-256 do segredo, não o segredo ECDH bruto; (3) o `salt` (`:90`) não entra em nenhum HKDF e o info é do esquema antigo `aesgcm` enquanto o cabeçalho declara `aes128gcm` (`:45`); (4) `ImportECPrivateKey` (`:171`) espera SEC1 DER, e chave VAPID usual é o escalar bruto.
- **Impacto:** qualquer assinatura real cai no `catch` (`:66`); o alerta por push nunca chega. Sem teste. Conclusão por leitura; não executado contra navegador.
- **Correção recomendada:** trocar pela biblioteca `WebPush` (web-push-csharp) ou `Lib.Net.Http.WebPush`; devolver resultado que distinga 404/410 (`:51-55`) para desativar assinatura expirada.

### LOG-07 — E-mail via Resend usa HttpClient sem BaseAddress nem Authorization
- **Severidade:** ALTO · **Status:** Corrigido nos PRs #251 (interface resolvida pelo cliente tipado) e #268 (endereço absoluto e `Authorization` montados a cada requisição a partir das opções vigentes; timeout de 20 s)
- **Onde:** `Infra/DependencyInjection.cs:180-185` (e `:187-188` para o push); `Infra/Alertas/ResendEmailService.cs:35`
- **Problema:** `AddHttpClient<ResendEmailService>(…)` registra o cliente tipado, mas `AddScoped<IEmailAlertaService, ResendEmailService>()` faz o container construir a classe com o `HttpClient` padrão. O padrão correto já está no mesmo arquivo para o WhatsApp (`:253`).
- **Impacto:** `PostAsJsonAsync("emails", …)` lança (URI relativa sem BaseAddress), engolido pelo `catch` (`:46`) → nenhum e-mail de alerta sai. Leitura de código; não executado.
- **Correção recomendada:** `AddScoped<IEmailAlertaService>(sp => sp.GetRequiredService<ResendEmailService>())` (idem `IPushAlertaService`) ou `AddHttpClient<IEmailAlertaService, ResendEmailService>`; definir `Timeout`; mover o header para dentro do serviço (hoje a ApiKey é capturada no startup, `:179`).

### LOG-08 — Conciliar item bancário não valida a movimentação
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #279 (`ConciliarItemAsync` exige movimentação existente, da conta do extrato, não cancelada e sem vínculo com outro item; senão 400)
- **Onde:** `App/Conciliacao/ConciliacaoAppService.cs:84-94`; `Domain/Conciliacao/ItemConciliacao.cs:76-80`
- **Problema:** `request.MovimentacaoId` é gravado sem verificar que existe, pertence à conta bancária da conciliação, não está cancelada nem já vinculada; `Conciliar` não checa o status atual do item (ver ARQ-04). `InvalidOperationException` do domínio não é convertida em validação.
- **Impacto:** a mesma movimentação pode ser ligada a dois itens; um id inexistente marca o item como conciliado.
- **Correção recomendada:** carregar a movimentação (tenant + conta bancária), checar unicidade dentro da conciliação e status `Pendente`.

### LOG-09 — CSV de extrato: formato rígido e conversão de valor que corrompe decimais com ponto
- **Severidade:** MÉDIO · **Status:** Corrigido nos PRs #256 (valor por `ValorMonetarioParser`) e #279 (`ExtratoCsvReader`: colunas pelo cabeçalho — data, descrição/histórico, valor ou crédito/débito, documento —, aspas, separador `;`, `,` ou tab, UTF-8 com recuo para Latin-1; a resposta traz `linhasIgnoradas` e o erro de arquivo vazio explica o formato aceito)
- **Onde:** `App/Conciliacao/ConciliacaoAppService.cs:196-219`
- **Problema:** assume colunas fixas `data;descricao;valor;documento`, split ingênuo e `Replace(".", "")` no valor.
- **Impacto:** `1234.56` vira `123456`. CSV separado por vírgula com `1.234,56` é partido em colunas erradas. Linhas não reconhecidas são descartadas em silêncio. O formato aceito não está descrito na mensagem de erro nem em docs.
- **Correção recomendada:** detectar o formato do número pelo último separador, usar parser CSV com aspas e devolver a contagem de linhas ignoradas.

### LOG-10 — Parse do payload sugerido depende da cultura do servidor
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #279 (valores por `ValorMonetarioParser` e datas por `TryParseExact` com cultura invariante)
- **Onde:** `App/ImportacoesWhatsapp/ImportacaoWhatsappSuggestionPayload.cs:154, 166`
- **Problema:** `decimal.TryParse(string)` e `DateOnly.TryParse(string)` sem cultura.
- **Impacto:** `"1.234,56"` ou `"10/03/2026"` mudam de resultado conforme a cultura do processo. Risco latente: o formato real emitido pelo extrator não foi verificado.
- **Correção recomendada:** `CultureInfo.InvariantCulture` + `TryParseExact("yyyy-MM-dd")`, com fallback pt-BR explícito.

### LOG-11 — `stop_reason = max_tokens` não é tratado (padrão de 1024 tokens)
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #279 (chamada de ferramenta cortada por `max_tokens` não é executada e o modelo é avisado; texto cortado é continuado até 2 vezes e, se ainda cortado, recebe aviso; `length` do provedor OpenAI-compatível mapeado; `MaxTokens` padrão 4096)
- **Onde:** `App/FinanceAI/FinanceAgentService.cs:85`; `App/FinanceAI/LlmOptions.cs:24`; `Infra/FinanceAI/AnthropicLlmClient.cs:29`; `Infra/FinanceAI/OpenAiCompatibleLlmClient.cs:88-93`
- **Problema:** resposta cortada por limite de tokens é tratada como resposta final; chamada de ferramenta cortada chega com JSON incompleto.
- **Impacto:** `confirmar_importacao_fatura_cartao` e `gerar_excel` exigem que o modelo reemita todos os itens; fatura com 60 linhas não cabe em 1024 tokens → texto cortado ou erro de JSON inválido, sem explicação.
- **Correção recomendada:** detectar `max_tokens`/`length`; anexar aviso e pedir continuação; para ferramentas de lote, guardar a prévia no servidor e confirmar por ID; subir o padrão para ~4096.

### LOG-12 — Ferramenta `gerenciar_compra_planejada` usa o ID do usuário como `pagadorId`
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #277 (`pagadorId` obrigatório, resolvido por nome via `ResolvedorArgumentos` e validado pelo serviço; nunca o ID do usuário)
- **Onde:** `App/FinanceAI/Tools/GerenciarCompraPlaneiadaTool.cs:112-113`
- **Problema:** `pagadorId` omitido vira `context.UsuarioId`, mas o campo é FK de pessoa (`Infra/Persistence/Configurations/PlanejamentoCompraConfiguration.cs:50`). No WhatsApp sem usuário vinculado e em API key o valor é `Guid.Empty`.
- **Impacto:** "planeja a compra de uma TV" sem pagador falha por FK, com erro genérico para o modelo.
- **Correção recomendada:** aceitar `pagador` por nome via `ResolvedorArgumentos`; quando omitido, gravar nulo ou pedir.

### LOG-13 — Ferramenta `buscar_dashboard` soma lançamentos cancelados
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #279 (canceladas e contas consolidadas de fatura fora de anomalias, fluxo e resumo por categoria; `dias`/`meses` limitados; consulta de anomalias passou a ser traduzível)
- **Onde:** `App/FinanceAI/Tools/BuscarDashboardTool.cs:66-69,98-110,144-150,179-185`
- **Problema:** anomalias, fluxo de caixa, resumo por categoria e por responsável não excluem `StatusConta.CanceladaId`. `dias` e `meses` não têm limite.
- **Impacto:** despesa cancelada de R$ 2.000 continua no total da categoria e pode ser apontada como anomalia; o número diverge de `buscar_gastos_por_categoria`.
- **Correção recomendada:** mesmo filtro de status das demais; limitar `dias` (≤ 365) e `meses` (≤ 24); idealmente usar só o `DashboardAppService`.

### LOG-14 — Ferramenta `gerar_relatorio`: "por responsável" agrupa por fornecedor e vencidos só contam Pendente
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #279 (responsável = `PagadorId`; vencidas incluem Pendente/Parcial com vencimento passado e usam o saldo restante; Parcial conta como pendente)
- **Onde:** `App/FinanceAI/Tools/GerarRelatorioTool.cs:58-66,71-81`
- **Problema:** `despesasPorResponsavel` agrupa por `RecebedorId`. Vencidas filtram `PendenteId` com vencimento < hoje, mas o job (`App/Financeiro/Status/AtualizacaoStatusContasService.cs:29,37`) muda essas contas para `VencidaId`. A descrição promete "evolução do saldo", não retornada.
- **Impacto:** "responsáveis" aparecem como supermercado e posto; depois que o job roda, o total de vencidas fica próximo de zero.
- **Correção recomendada:** agrupar por `PagadorId`; considerar `VencidaId` e `ParcialId`; ajustar a descrição.

### LOG-15 — Ferramenta `projetar_fluxo_caixa` ignora contas Vencidas, Parciais, Futuras e Em fatura
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #279 (Pendente, Vencida, Parcial, Futuro e Em fatura, sem duplicar a conta consolidada da fatura, pelo saldo restante; atrasadas entram no dia de hoje)
- **Onde:** `App/FinanceAI/Tools/ProjetarFluxoCaixaTool.cs` (filtro só `StatusConta.PendenteId`); conjunto correto em `App/FinanceAI/Agente/Operacoes/LiquidarLancamentoOperacao.cs:221`
- **Problema:** a projeção considera apenas Pendente.
- **Impacto:** recorrências futuras, compras no cartão e contas atrasadas ficam fora; a projeção sai otimista.
- **Correção recomendada:** usar o conjunto de status em aberto (Pendente, Vencida, Parcial com saldo, Futuro) e incluir faturas abertas.

### LOG-16 — Alerta de limite de orçamento é reenviado todo dia
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #279 (deduplicação do aviso de orçamento por meta, competência e faixa 90/100%, sem a data)
- **Onde:** `App/FinanceAI/AlertasVencimentoService.cs` e `App/FinanceAI/AlertasEmailPushService.cs` (`JaEnviouAsync` inclui `DataEnvio == hoje`)
- **Problema:** a deduplicação vale só para o mesmo dia.
- **Impacto:** categoria passa de 90% no dia 10: o mesmo aviso chega por WhatsApp, e-mail e push todos os dias até o fim do mês.
- **Correção recomendada:** deduplicar por (tipo, categoria, competência, faixa 90%/100%) sem a data.

### LOG-17 — Ferramenta `criar_item_conciliacao` deixa pessoa órfã e busca recebedor sensível a maiúsculas
- **Severidade:** MÉDIO · **Status:** Corrigido nos PRs #277 (busca do recebedor sem diferenciar maiúsculas) e #279 (item e sessão conferidos — item pendente da sessão, fatura aberta — antes de cadastrar o recebedor)
- **Onde:** `App/FinanceAI/Tools/CriarItemConciliacaoTool.cs:61-63,75-76,169`
- **Problema:** `p.Nome.Contains(recebedorNome)` vira LIKE sensível a maiúsculas no PostgreSQL, inclui inativos e não tem ordem; se não achar, cria a pessoa e salva antes de validar categoria/forma de pagamento. O schema diz que pagador omitido "usa o usuário logado", mas o código passa nulo.
- **Impacto:** "padaria do zé" não encontra "Padaria do Zé" e cria cadastro duplicado, que fica gravado mesmo se a categoria for inválida.
- **Correção recomendada:** usar `ReferenciaResolver`, validar tudo antes do primeiro `SaveChanges` e corrigir o schema.

### LOG-18 — Normalização de e-mail divergente entre `Usuario` e `ConviteFamilia`
- **Severidade:** MÉDIO (um relatório classificou como BAIXO) · **Status:** Corrigido no PR #279 (`Usuario` grava e-mail em minúsculas como `ConviteFamilia`; migration `UsuarioEmailMinusculo` normaliza os existentes)
- **Onde:** `Domain/Identidade/Usuario.cs:52` (`Trim`); `Domain/Identidade/ConviteFamilia.cs:59-60` e `App/Identidade/FamiliaAppService.cs:151` (minúsculas); comparações em `App/Identidade/AuthAppService.cs:125` e `FamiliaAppService.cs:154, 165`
- **Problema:** o convite é normalizado para minúsculas, o e-mail do usuário não.
- **Impacto:** conta que devolve `Joao.Silva@empresa.com` → convite para `joao.silva@empresa.com` não casa no login (usuário ganha workspace novo), a checagem "já é membro" não detecta e o limite de 3 participações não é verificado.
- **Correção recomendada:** normalizar `Usuario.Email` para minúsculas em `AtualizarPerfil` + migration de `lower(email)`.

### LOG-19 — `ApplyPagination` reordena por reflexão e descarta a ordenação montada pelo service
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #279 (`ApplyPagination` só pagina; mantém a ordenação do serviço e acrescenta `Id` como desempate)
- **Onde:** `App/Common/Pagination/QueryableExtensions.cs:11-28`; chamadas em `App/Cadastros/Cartoes/CartaoAppService.cs:62-85`, `ContasBancarias/ContaBancariaAppService.cs:84-109`, `FormasPagamento/FormaPagamentoAppService.cs:75-95`, `ContasGerenciais/ContaGerencialAppService.cs:87-146`, `Pessoas/PessoaAppService.cs:87-110`
- **Problema:** os services montam `OrderBy(...).ThenBy(Nome)` e depois `ApplyPagination` aplica novo `OrderBy` pela propriedade de mesmo nome, substituindo a ordenação. Aceita qualquer propriedade pública da entidade.
- **Impacto:** `sortBy=ativo` em Pessoas: desempate some e itens repetem/somem entre páginas; `sortBy=codigo` em Contas Gerenciais: tratamento de nulos (linhas 89-97) descartado; `sortBy` em propriedade não mapeável → 500. `FaturaCartaoAppService.cs:196` já contorna passando `SortBy = null`.
- **Correção recomendada:** separar `ApplyPaging` (só Skip/Take) para quem já ordena; ordenação dinâmica só com allowlist e desempate por `Id`.

### LOG-20 — Qualquer `OperationCanceledException` é tratado como "cliente desconectou"
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #279 (499 só com `RequestAborted` cancelado; timeout de dependência vira 504 `TIMEOUT` com log)
- **Onde:** `Api/Middleware/ExceptionHandlingMiddleware.cs:56-61`
- **Problema:** o `catch` não confere `context.RequestAborted.IsCancellationRequested`; `HttpClient` lança `TaskCanceledException` em timeout com o cliente ainda conectado.
- **Impacto:** timeout no provedor de LLM, no BCB ou na bridge → 499 com corpo vazio e nada no log.
- **Correção recomendada:** `catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)`; o restante cai no handler genérico ou em 504 dedicado.

### LOG-21 — HMAC da bridge é calculado sobre corpo vazio
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #274 (`InternalApiKeyFilter` como `IAsyncResourceFilter` sobre os bytes crus; assinatura nova com timestamp e nonce contra replay, migração controlada por `WhatsappBridge:AssinaturaObrigatoria`; teste de integração com segredo configurado em `WhatsappWebhookAssinaturaTests`)
- **Onde:** `Api/Filters/InternalApiKeyAttribute.cs:14,36-51`; uso em `Api/Controllers/WhatsappController.cs:16-21`; assinatura na bridge em `controle-financeiro-infra/whatsapp-bridge/src/backend-client.ts:27-42`
- **Problema:** o atributo é `IAsyncActionFilter`, que roda depois do model binding; o `[FromBody]` já consumiu o corpo e `ReadToEndAsync` devolve `""`. O filtro vizinho `ValidateWebhookSignatureFilter` faz certo (`IAsyncResourceFilter`).
- **Impacto:** ao definir `WhatsappBridge__HmacSecret` nos dois lados, todo `POST /agente/whatsapp/mensagem` responde 401 e o bot para. Se hoje funciona, é porque o segredo está vazio e só a API key protege. Os testes (`tests/ControleFinanceiro.Api.Tests/FinanceAI/WhatsappWebhookInternalApiKeyTests.cs`) cobrem só a API key. Confiança alta pela leitura, mas não executado: fazer teste de integração com segredo configurado antes de corrigir.
- **Correção recomendada:** transformar em `IAsyncResourceFilter` lendo bytes crus; idealmente unificar os dois filtros.

### LOG-22 — `PdfTextTokenizer` derruba a extração em PDFs comuns e não limita descompressão
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #279 (CMap UTF-16BE com pares substitutos e dígitos sobrando; faixas em substitutos ignoradas; escape octal acima de 255; descompressão limitada a 20 MB por stream e 60 MB no total; `(` sem fechamento encerra a varredura do stream; erro inesperado vira lista vazia — "PDF sem texto legível"; datas inválidas como "45/67" ignoradas no normalizador de fatura). O tokenizer foi mantido: o leitor Bradesco ainda depende dele
- **Onde:** `Infra/ImportacoesWhatsapp/PdfTextTokenizer.cs:163` e `:361`, `:359-361`, `:78-87`, `:207-290`; chamadas sem `try` em `DefaultDocumentExtractor.cs:66-83` e `BradescoPdfFaturaReader.cs:54`; `CardInvoiceTextNormalizer.cs:563,604,619,673`
- **Problema:** (1) CMap ToUnicode com par substituto (qualquer emoji) ou alvo com número de dígitos hex não múltiplo de 4 → `ArgumentOutOfRangeException`; (2) `ZLibStream.CopyTo` sem teto; (3) cada `(` sem fechamento varre até o fim do stream (custo quadrático). Idem `new DateOnly(...)` com dia/mês inválido (token "45/67").
- **Impacto:** PDF legítimo com emoji no mapa de fontes vira 500; PDF malicioso de usuário autenticado consome memória/CPU do único container.
- **Correção recomendada:** try/catch devolvendo falha amigável; limitar saída descomprimida (ex.: 20 MB) e pular streams de imagem; tratar surrogates. Melhor: remover o tokenizer e usar só PdfPig.

### LOG-23 — Jobs de alerta usam hora local do servidor e pulam o dia se houver restart
- **Severidade:** MÉDIO (a parte do job de WhatsApp foi classificada como BAIXO) · **Status:** Corrigido no PR #279 (`AgendaDiaria` no horário de Brasília; na subida, se o horário do dia já passou, roda na hora)
- **Onde:** `Infra/Alertas/AlertasEmailPushHostedService.cs:22-24`, `:55-60`; `Infra/FinanceAI/AlertasWhatsappHostedService.cs:24,60`; `Api/appsettings.json:77` (`HoraExecucao: 8`)
- **Problema:** `DateTime.Now` no container é UTC; 8h vira 5h em Brasília. Se o processo sobe depois do horário (deploy às 08:10 UTC), a próxima execução é só no dia seguinte. Sem lock entre instâncias.
- **Impacto:** alertas de vencimento de madrugada; dia de deploy sem alerta.
- **Correção recomendada:** calcular com `TimeZoneInfo` (`America/Sao_Paulo`); na subida, executar imediatamente se o horário do dia já passou (depois de corrigir o índice único de INT-21).

### LOG-24 — Liquidar conta cancelada resulta em 500
- **Severidade:** BAIXO · **Status:** Corrigido nos PRs #251/#268 (via LOG-05: 422 `BUSINESS_RULE`); teste de regressão no PR #279
- **Onde:** `App/Financeiro/ContasPagar/ContaPagarLiquidacaoService.cs:27-28,58,99`; `App/Financeiro/ContasReceber/ContaReceberLiquidacaoService.cs:28-29,53,77`
- **Problema:** só `LIQUIDADA` é barrada com erro de validação; para `CANCELADA` o domínio lança sem conversão. O mesmo vale para `regra.Encerrar` com data anterior ao início (`ContaPagarRecorrenciaService.cs:303`).
- **Impacto:** erro 500 em fluxo de usuário.
- **Correção recomendada:** validar status antes ou converter com `helper.ConverterParaValidacao`.

### LOG-25 — Investimentos: paginação sem limites e indicadores nulos em cache
- **Severidade:** BAIXO · **Status:** Corrigido no PR #279 (página ≥ 1 e tamanho 1–100; indicadores do BCB por cliente tipado na Infrastructure com timeout de 10 s; cache de 6 h só com todos os indicadores, 30 min se parcial e nenhum se todos nulos)
- **Onde:** `App/Financeiro/Investimentos/InvestimentoAppService.cs:120-127,154-205`
- **Problema:** `PageSize = 0` ou `Page = 0` geram divisão por zero / `Skip` negativo. Se as três chamadas ao BCB falharem, o resultado nulo fica 6h em cache. `new HttpClient` e chamada HTTP externa dentro da camada Application.
- **Impacto:** erro em parâmetros inválidos; indicadores vazios por horas após falha transitória.
- **Correção recomendada:** clamp de página; não cachear resultado todo nulo; mover para client em Infrastructure via `IHttpClientFactory`.

### LOG-26 — Pequenos desvios em consultas
- **Severidade:** BAIXO · **Status:** Corrigido no PR #279 (filtro explícito por `CANCELADA` funciona; ordenação por quantidade de itens usa a contagem; cursor normaliza status e aplica VENCIDA efetiva; busca de planos sem diferenciar maiúsculas)
- **Onde e problema:** `App/Financeiro/Movimentacoes/MovimentacaoFinanceiraAppService.cs:58,96-100` (filtrar por `CANCELADA` nunca retorna nada); `App/Financeiro/Faturas/FaturaCartaoAppService.cs:187-189` (ordenar por "quantidadeitens" ordena por valor); `App/Financeiro/ContasPagar/ContaPagarQueryService.cs:625,671-672` (cursor compara status sem normalizar e não aplica o status efetivo VENCIDA); `App/Financeiro/Planos/PlanoAppService.cs:62` (busca sensível a maiúsculas).
- **Impacto:** filtros e ordenações que não fazem o que o nome diz.
- **Correção recomendada:** ajustes pontuais.

### LOG-27 — Tokens contados em dobro por chamada de ferramenta e total de mensagens fixo em 0
- **Severidade:** BAIXO · **Status:** Corrigido no PR #279 (tokens da rodada só na primeira chamada; consumo do turno gravado na mensagem do assistente — colunas `TokensEntrada`/`TokensSaida`; `TotalMensagens` preenchido na lista de conversas)
- **Onde:** `App/FinanceAI/FinanceAgentService.cs:113-114`; `Api/Controllers/AgenteController.cs:113`
- **Problema:** cada chamada da rodada recebe o uso de tokens da rodada inteira; o último campo de `ConversaResumoResponse` é sempre 0.
- **Impacto:** soma de custo por `AiToolCall` inflada; lista de conversas com contagem zerada.
- **Correção recomendada:** gravar o uso por rodada (na mensagem) e preencher a contagem real.

### LOG-28 — `HistoricoConversa` associa chamadas de ferramenta por igualdade exata de `CreatedAtUtc`
- **Severidade:** BAIXO · **Status:** Corrigido no PR #279 (`ai_tool_calls.MensagemId` liga a chamada à mensagem do turno; histórico agrupa por ela, com recuo por horário para registros antigos)
- **Onde:** `App/FinanceAI/Agente/HistoricoConversa.cs`
- **Problema:** o vínculo entre mensagem do assistente e suas chamadas depende de timestamps idênticos, não de chave.
- **Impacto:** qualquer mudança que grave os registros em momentos diferentes (como INT-41) quebra o reenvio das chamadas e o "sim" deixa de encontrar a operação pendente.
- **Correção recomendada:** gravar `MensagemId` (ou índice de turno) em `AiToolCall`.

### LOG-29 — Pequenos defeitos pontuais no agente
- **Severidade:** BAIXO · **Status:** Corrigido no PR #279 (valor numérico fora de faixa ou acima de 999.999.999,99 vira pendência; `mesReferencia` dos insights validado como `yyyy-MM` (400); "documento" do WhatsApp recusado com orientação; `CriarPushSubscriptionTemp` removido). O segundo `Replace` já era o espaço não separável (agora escrito como `\u00A0`) e `contaPaiId` inválido já retornava erro desde o PR #277
- **Onde:** `App/FinanceAI/Agente/Operacoes/DadosOperacao.cs:41-42,150-151`; `App/FinanceAI/Tools/GerenciarCategoriaTool.cs`; `App/FinanceAI/FinanceInsightsService.cs`; `App/FinanceAI/AlertasEmailPushService.cs:263-268`; `App/FinanceAI/WhatsappMensagemService.cs`
- **Problema:** `GetValue<decimal>()` lança para número fora da faixa e não há teto de valor; dois `Replace` de espaço idênticos (um deveria ser o espaço não separável); `contaPaiId` inválido é ignorado em silêncio; `mesReferencia` livre entra na chave de cache e no prompt; `CriarPushSubscriptionTemp` ignora o parâmetro `id`; tipo "documento" do WhatsApp não é tratado embora o prompt cite PDFs.
- **Impacto:** valor "1e30" gera erro técnico; categoria criada na raiz quando o pai foi digitado errado; PDF enviado pelo WhatsApp fica sem resposta útil.
- **Correção recomendada:** validar faixa de valor, devolver erro para `contaPaiId` inválido, validar `mesReferencia` como `yyyy-MM`, tratar ou recusar documento explicitamente.

### LOG-30 — Pessoa aceita contas gerenciais padrão sem validar existência/tenant
- **Severidade:** BAIXO · **Status:** Corrigido no PR #279 (`ContaGerencialDespesaId`/`ReceitaId` validados com `ContaGerencialLancamentoValidator` — existência no tenant, conta filha e tipo — ao criar e atualizar)
- **Onde:** `App/Cadastros/Pessoas/PessoaAppService.cs:221-222, 285-286` (comparar com `CartaoAppService.cs:275-318`); `Infra/Persistence/Configurations/PessoaConfiguration.cs:47-48` (sem FK)
- **Problema:** `ContaGerencialDespesaId`/`ContaGerencialReceitaId` são gravados direto do request.
- **Impacto:** ID inexistente, de outro tenant ou de conta-pai/tipo errado fica salvo e é sugerido depois como rateio padrão, falhando na criação da conta.
- **Correção recomendada:** reutilizar `ContaGerencialLancamentoValidator.ValidarContaLancavelPorTipoAsync`.

### LOG-31 — Filtros por enum inválido e curingas LIKE não tratados
- **Severidade:** BAIXO · **Status:** Corrigido no PR #279 (todas as buscas `LIKE` usam `PadraoLike` com escape de `%`, `_` e `\`; tipo fora do enum vira 400 — o binding já recusava, e o mapeamento no serviço agora também lança erro de validação)
- **Onde:** `App/Cadastros/FormasPagamento/FormaPagamentoAppService.cs:51, 56`; `ContasGerenciais/ContaGerencialAppService.cs:31, 36`; `Pessoas/PessoaAppService.cs:145-150`; buscas `EF.Functions.Like` em todos os `ListarAsync` (ex.: `CartaoAppService.cs:23`)
- **Problema:** `MapearTipo` lança `ArgumentOutOfRangeException` para valor fora do enum, fora de try/catch de validação; o termo de busca não escapa `%` e `_`.
- **Impacto:** `GET formas-pagamento?tipo=99` → 500. Buscar "50%" ou "a_b" retorna resultados errados.
- **Correção recomendada:** `Enum.IsDefined` com 400; helper único de busca que escape curingas.

### LOG-32 — Cookie de refresh com `SameSite` diferente em `FamiliasController` e `AuthController`
- **Severidade:** BAIXO · **Status:** Corrigido no PR #276 (`RefreshTokenCookie` único para `AuthController` e `FamiliasController`)
- **Onde:** `Api/Controllers/FamiliasController.cs:150-160` (`Strict` sempre) vs `Api/Controllers/AuthController.cs:54-64` (`None` em produção)
- **Problema:** lógica duplicada que divergiu. Se frontend e API forem cross-site, o navegador descarta o `Set-Cookie` Strict de `POST /familias` e `/familias/{id}/selecionar`.
- **Impacto:** a troca de workspace funciona por acaso — o cookie antigo permanece e o refresh antigo não é revogado (`FamiliaAppService.cs:421-435`) —, mas cada troca deixa um refresh token órfão válido por 30 dias (ver SEG-25). Se a troca passar a revogar o anterior, o usuário é deslogado no próximo refresh.
- **Correção recomendada:** um `RefreshTokenCookie` único (Set/Clear) usado pelos dois controllers, com validade de `Auth:RefreshTokenDays` em vez do `AddDays(30)` fixo.

### LOG-33 — Texto com encoding corrompido devolvido ao cliente
- **Severidade:** BAIXO · **Status:** Corrigido nos PRs #248 (`FamiliasController`) e #279 (`Program.cs`; `AuthAppService` já estava correto; `charset = utf-8` já no `.editorconfig`; teste varre `src` contra mojibake e U+FFFD)
- **Onde:** `Api/Controllers/FamiliasController.cs:46,57,68,92,104,116,138,147` (8 ocorrências de U+FFFD); `Api/Program.cs:37`; `App/Identidade/AuthAppService.cs:35, 65, 70, 73` (a linha 87 está correta)
- **Problema:** literais salvos com encoding errado ("Fam�lia n�o encontrada.", "UsuÃ¡rio desativado", "SessÃ£o expirada").
- **Impacto:** mensagens corrompidas na tela em 401, convite inválido e família inexistente.
- **Correção recomendada:** reescrever os literais e fixar `charset = utf-8` no `.editorconfig`.

### LOG-34 — Corpo acima do limite e resposta já iniciada caem no handler genérico
- **Severidade:** BAIXO · **Status:** Corrigido no PR #279 (`BadHttpRequestException` devolve o próprio status — 413 para corpo grande; com a resposta já iniciada só registra o erro)
- **Onde:** `Api/Middleware/ExceptionHandlingMiddleware.cs:92-103,115-131`
- **Problema:** (a) `BadHttpRequestException` vira 500 em vez do `StatusCode` da exceção (413/400); (b) `WriteErrorAsync` não confere `Response.HasStarted`.
- **Impacto:** upload de anexo de 13 MB → 500 em vez de 413; erro no meio do stream do agente gera segundo stack trace.
- **Correção recomendada:** `catch (BadHttpRequestException ex)` devolvendo `ex.StatusCode`; em `WriteErrorAsync`, se `HasStarted`, só logar.

---

## 6. Arquitetura e DDD

### ARQ-01 — Cerca de 20 ferramentas de escrita do agente não usam o pipeline novo e duplicam regra de negócio
- **Severidade:** ALTO · **Status:** Corrigido no PR #277 (complementa o #269: `gerenciar_pessoa`, `gerenciar_categoria`, `gerenciar_forma_pagamento`, `gerenciar_cartao`, `gerenciar_conta_bancaria`, `gerenciar_plano`, `gerenciar_investimento`, `gerenciar_compra_planejada`, `gerenciar_recorrencia`, `gerenciar_meta_orcamento`, `gerenciar_fechamento` e `criar_item_conciliacao` delegam aos app services das telas, leem argumentos por `ArgumentosFerramenta` e respondem por `RespostaFerramenta`/`ErroFerramenta`; a confirmação continua no `ExecutorFerramentas`. `gerenciar_fechamento` passa o usuário explicitamente, sem `ICurrentUser`, e ganhou `fechar`/`reabrir`)
- **Onde:** `App/FinanceAI/Tools/*.cs` (ex.: `GerenciarInvestimentoTool`, `GerenciarPlanoTool`, `GerenciarRecorrenciaTool`, `GerenciarFechamentoTool`, `GerenciarCartaoTool`, `GerenciarCategoriaTool`, `GerenciarContaBancariaTool`, `GerenciarFormaPagamentoTool`, `GerenciarMetaOrcamentoTool`, `GerenciarCompraPlaneiadaTool`, `ConfirmarImportacaoFaturaCartaoTool`, `CriarReembolsoTool`); pipeline novo em `App/FinanceAI/Agente/ExecutorFerramentas.cs` e `App/FinanceAI/Agente/Operacoes/OperacaoTool.cs`
- **Problema:** nenhuma ferramenta em `Tools/` usa `AgenteJson`, `ErroFerramenta` ou `IOperacaoAgente`. Todas fazem `JsonNode.Parse` + `GetValue<T>()` à mão, devolvem `{ erro = "..." }` sem estrutura, chamam entidades de domínio e `SaveChanges` direto. O pipeline novo cobre só 4 operações. INT-17, INT-18 e INT-19 são consequência direta. A documentação afirma o contrário.
- **Impacto:** cada regra nova nas telas precisa ser lembrada em dois lugares; o modelo recebe dois formatos de erro e dois protocolos de escrita.
- **Correção recomendada:** migrar por prioridade para `IOperacaoAgente` delegando aos app services: 1) fatura, cancelar, alterar; 2) importação de fatura e reembolso; 3) cadastros `gerenciar_*` (adaptador genérico com resumo + confirmação).

### ARQ-02 — Estado em disco local do container: anexos, importações, arquivos do agente e logs
- **Severidade:** ALTO (um relatório classificou como MÉDIO) · **Status:** Corrigido no PR #280 (o dono confirmou que o serviço no Railway não tem volume. Sem custo nem serviço novo, o conteúdo de anexos, arquivos de importação do WhatsApp e arquivos gerados pelo agente fica no próprio PostgreSQL, tabela `arquivos_armazenados` (`bytea` com `STORAGE EXTERNAL`, isolada por família pelo filtro de tenant), atrás de `IAnexoFileStorage`, `IFileStorage` e `IAgentFileService`; leitura em blocos de 1 MB com `substr` (download com `Range` sem carregar o arquivo inteiro); OCR/pypdf seguem em diretório temporário; limpeza de 7 dias do agente apaga no banco e `IFileStorage.RemoverAsync` fica para a retenção de 90 dias das importações (SEG-38). Registros antigos apontando para `App_Data` respondem 404 amigável. `Armazenamento:Provedor=Local` mantém o disco para desenvolvimento. Chaves do Data Protection (LOG-03) e logs sem sink de arquivo fora de Development (ARQ-09) já estavam resolvidos. Ver `docs/ARMAZENAMENTO_DE_ARQUIVOS.md`)
- **Onde:** `Infra/Anexos/LocalAnexoFileStorage.cs:20-22`; `Infra/ImportacoesWhatsapp/LocalImportFileStorage.cs:29-34`; `Infra/FinanceAI/LocalAgentFileService.cs:7`; `Infra/DependencyInjection.cs:210`; `Dockerfile` (sem `VOLUME`); logs em arquivo em `Api/Program.cs:50-56`
- **Problema:** tudo vai para `App_Data/...` relativo a `/app`, e as chaves do Data Protection ficam no keyring padrão do container. Não há volume declarado no Dockerfile nem no `railway.toml`. **Não foi possível confirmar se existe volume no serviço em produção.**
- **Impacto:** se não houver volume, cada deploy apaga anexos e comprovantes enquanto os registros continuam no banco (`GET /anexos/{id}/conteudo` passa a dar 404/500; `FileNotFoundException` em `LocalAnexoFileStorage.cs:64`) e troca as chaves do Data Protection (ver LOG-03). O sink de arquivo do Serilog (até 30 × 10 MB) é inútil nesse cenário.
- **Correção recomendada:** confirmar no Railway; montar volume em `/app/App_Data` e apontar storage + `PersistKeysToFileSystem` para ele, ou `PersistKeysToDbContext<AppDbContext>` e bucket compatível com S3 para arquivos. Remover o sink de arquivo em produção.

### ARQ-03 — Máquina de estados de ContaPagar/ContaReceber não é protegida pelo agregado
- **Severidade:** MÉDIO · **Status:** Parcial no PR #277 (transições só pelo agregado: `Liquidar`, `RegistrarPagamentoParcial`, `Cancelar` e `Estornar` com guardas em `ContaFinanceiraRegras`; `Atualizar` não recebe mais status. Mantido: a conta bancária planejada e a da liquidação continuam no mesmo campo — separar exige coluna nova e migration, e o estorno preserva o valor em vez de apagá-lo)
- **Onde:** `Domain/Financeiro/ContaPagar.cs:521-532, 524, 578-588, 607-615, 746-751`; `Domain/Financeiro/ContaReceber.cs:251-279, 297-308, 333-343, 361-369, 437`
- **Problema:** `Liquidar(data, conta, statusContaLiquidadaId)` aceita qualquer Guid e não barra conta já liquidada; é chamado com `ParcialId` (`ContaPagarLiquidacaoService.cs:85, 99`) e ainda emite `ContaPagarLiquidadaEvent` com o valor cheio (de novo em `:182`). `Atualizar(..., statusContaId, ...)` grava o status recebido. `Cancelar(statusContaCanceladaId)` aceita qualquer Guid e permite cancelar conta Parcial. `Estornar` zera `ContaBancariaId`, apagando a conta bancária planejada.
- **Impacto:** hoje a Application evita os piores casos (`LiquidacaoService.cs:27`, `SharedHelper.cs:272-273`), mas qualquer caminho novo (ferramenta do agente, importação) corrompe estado sem o domínio reclamar.
- **Correção recomendada:** `Liquidar(data, conta)`, `RegistrarPagamentoParcial(...)`, `Cancelar()`, `Estornar()` sem parâmetro de status; `Atualizar` sem status; guardar a conta bancária prevista separada da de liquidação.

### ARQ-04 — Conciliação: itens mudam de estado sem guarda e o progresso tem duas implementações
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #277 (`ItemConciliacao` com guardas de transição; o progresso da `Conciliacao` tem uma só implementação, `AtualizarProgresso`)
- **Onde:** `Domain/Conciliacao/ItemConciliacao.cs:54-68, 76-86`; `Domain/Conciliacao/Conciliacao.cs:83-106`
- **Problema:** `Conciliar` não verifica o status atual. `Ignorar` só barra item com `ContaPagarVinculadaId`, então um item de extrato conciliado pode ser ignorado. `ItemConciliacao.Criar` é público e sem validação (descrição nula → `NullReferenceException`, valor 0 aceito). `ConciliarItem`/`IgnorarItem` repetem o cálculo de `AtualizarProgresso` sem o ramo que volta para EmRevisao.
- **Impacto:** reprocessar o mesmo item troca a movimentação vinculada silenciosamente; não há operação de desfazer.
- **Correção recomendada:** guarda "somente Pendente" em `Conciliar`/`Ignorar` (idempotente para o mesmo id), `AtualizarProgresso()` nos três métodos, validar em `Criar`.

### ARQ-05 — `PlanejamentoCompra` aceita qualquer status em `Atualizar` e reverte sem guardas
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #277 (`PlanejamentoCompra.Atualizar` não recebe status; mudanças de status só por transições com guarda, usadas pelo `PlanejamentoCompraAppService.AlterarStatusAsync`)
- **Onde:** `Domain/PlanejamentoCompras/PlanejamentoCompra.cs:85-142, 161-183`
- **Problema:** `Criar`/`Atualizar` gravam o `status` recebido. `ReverterParaPlanejada` e `CancelarPlanejamento` apagam o vínculo com a conta a pagar sem checar nada. `MarcarComoConvertidaEmContaPagar` usa `DateTime.UtcNow` interno.
- **Impacto:** a ferramenta do agente (`GerenciarCompraPlaneiadaTool.cs:200-212`) cancela ou reverte uma compra já convertida, e a conta a pagar gerada fica órfã.
- **Correção recomendada:** tirar `status` de `Atualizar`; exigir conta desvinculada ou cancelada para reverter/cancelar.

### ARQ-06 — ContasPagar e ContasReceber (Application) são cópias que já divergiram
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #277 (divergências de contas a receber resolvidas: edição que cria recorrência gera as ocorrências na mesma transação; liquidação com "atualizar recorrência" atualiza as ocorrências seguintes; edição da 1ª parcela, ou com o novo `AtualizarParcelasFuturas`, propaga; pagador/recebedor validados pelos papéis; pausa respeita `aPartirDe`; `GerarOcorrenciasAsync` já delegava a `GerarPorRegraAsync`. Extraído o que era idêntico na configuração de recorrência para `RecorrenciaContaConfiguracao`; o restante dos pares segue separado, para extrair aos poucos)
- **Onde:** pares `ContaPagar*`/`ContaReceber*` em `App/Financeiro/` (QueryService, SharedHelper, RecorrenciaService, LiquidacaoService, CriacaoService)
- **Problema:** mesma lógica mantida duas vezes. Divergências já existentes: ContaReceber `AtualizarAsync` com nova recorrência não gera ocorrências (`ContaReceberRecorrenciaService.cs:38-44,84` vs `ContaPagarRecorrenciaService.cs:122-128`); `GerarOcorrenciasAsync` de CR duplica `GerarPorRegraAsync` (`:150-165` vs `:171-187`); CR não atualiza ocorrências futuras ao liquidar com `AtualizarRecorrencia` (CP faz em `ContaPagarLiquidacaoService.cs:61-66`); `aPartirDe` é ignorado em CR (`:190-200`); CR não propaga edição para parcelas; CR não valida `EhPagador`/`EhRecebedor`.
- **Impacto:** cada correção precisa ser feita duas vezes e metade é esquecida. (Duplicação equivalente no domínio: CC-02.)
- **Correção recomendada:** extrair gradualmente o que é idêntico, começando pelos pontos tocados pelas correções deste documento.

### ARQ-07 — Anexos: arquivo gravado antes do banco, tipo confiado ao cliente, persistência em disco local
- **Severidade:** MÉDIO · **Status:** Corrigido nos PRs #277 e #280 (o `Anexo` é criado antes e seu `Id` é a chave no storage; o arquivo é apagado se o `SaveChanges` falhar; assinatura do conteúdo (magic bytes) conferida contra a extensão/MIME; workspace resolvido como no restante da API. (e) corrigido no PR #280: o conteúdo do anexo fica no PostgreSQL (ver ARQ-02), a chave é `banco:{anexoId}` e a exclusão apaga o conteúdo; anexo cujo arquivo se perdeu responde 404 amigável)
- **Onde:** `App/Anexos/AnexoAppService.cs:55-76, 106-110, 126-147`; `Infra/Anexos/LocalAnexoFileStorage.cs:20-21`
- **Problema:** (a) o arquivo é salvo antes do `SaveChangesAsync` (órfão em disco se o banco falhar; idem na exclusão); (b) o `Guid.NewGuid()` passado ao storage não é o `Id` do `Anexo`; (c) MIME e extensão vêm do cliente, sem checar assinatura do conteúdo; (d) usa `currentUser.FamiliaId`, enquanto outros pontos usam `dbContext.WorkspaceCorrente ?? WorkspaceId ?? FamiliaId` (`DashboardDbHelpers.cs:152`); (e) storage em disco do container (ver ARQ-02; não verificado).
- **Impacto:** arquivos órfãos; conteúdo arbitrário servido com o MIME declarado (mitigado: download como attachment e autenticado); perda de anexos se (e) se confirmar.
- **Correção recomendada:** criar o `Anexo` antes e usar seu `Id` no caminho; apagar o arquivo se o `SaveChanges` falhar; validar magic bytes.

### ARQ-08 — Migrations rodam em background depois de a API aceitar tráfego, e a falha final é engolida
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #277 (`/health/ready` fica não pronto até as migrations terminarem e reporta a falha; o Railway usa `/health/ready` como healthcheck)
- **Onde:** `Api/BackgroundServices/MigrationStartupService.cs:11-18,44-54`; `railway.toml:5` (`healthcheckPath = "/health/live"`)
- **Problema:** `StartAsync` só registra um callback em `ApplicationStarted` que dispara `Task.Run`. O `throw` da linha 53 acontece numa task descartada. O healthcheck só tem o check `self`.
- **Impacto:** deploy com migration nova: a versão é promovida assim que `/health/live` responde; durante a migration (ou para sempre, se falhar nas 5 tentativas) o código novo roda contra o schema antigo. Os workers também começam antes do schema estar pronto.
- **Correção recomendada:** aplicar migrations de forma síncrona antes de `app.Run()` (falhando o startup), ou health check "migrations" e apontar o Railway para `/health/ready`.

### ARQ-09 — Serilog ignora a configuração: produção loga em Debug
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #277 (`SerilogConfiguracao` lê o nível da configuração por ambiente; fora de Development o padrão é Information e o formato é JSON compacto)
- **Onde:** `Api/Program.cs:41-59`; `Api/appsettings.Production.json:8-14`; `Api/appsettings.json:26-31`
- **Problema:** o logger é montado em código com `MinimumLevel.Debug()` e sem `ReadFrom.Configuration`; a seção `Logging:LogLevel` só vale para o provider padrão, que o Serilog substitui.
- **Impacto:** todo `LogDebug` sai em produção, inclusive o que registra telefone (`WhatsappMensagemService.cs:30`). O console usa template de texto e o arquivo (efêmero) é o que sai em JSON — invertido para quem coleta stdout.
- **Correção recomendada:** nível mínimo por ambiente (`Information` em produção); console com `CompactJsonFormatter` em produção; remover o sink de arquivo ou a seção `Logging` morta.

### ARQ-10 — Controllers com acesso direto ao DbContext e regra de negócio
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #277 (`AlertasController` e `PerfilWhatsappController` delegam a `NotificacaoAppService` e `PerfilWhatsappAppService`; a geração do QR do WhatsApp fica no controller por ser ponte com a infraestrutura)
- **Onde:** `Api/Controllers/AlertasController.cs:19-164`; `Api/Controllers/PerfilWhatsappController.cs:17-162`
- **Problema:** os dois injetam `IAppDbContext`, fazem consultas, criam entidades e decidem valores padrão (`AlertasController.cs:39`; `PerfilWhatsappController.cs:116`). São os únicos fora do padrão "controller fino + app service", e é onde mora SEG-04.
- **Impacto:** defaults duplicados com o domínio podem divergir; regra não testável sem HTTP. Com API key, `currentUser.UserId` é o Id da chave (`ApiKeyAuthenticationHandler.cs:108`): `PUT /alertas/configuracao` ou `PUT /perfil/whatsapp` estouram em FK → 500.
- **Correção recomendada:** extrair `NotificacaoAppService` e `PerfilWhatsappAppService`; neles, rejeitar `auth_method=api_key` com 403.

### ARQ-11 — `CriarParaFatura` cria conta sem rateios; conta única ignora `dataAtual`
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (a conta criada para a fatura recebe rateio e respeita a data informada; o pagamento de fatura é reconhecido por `EhPagamentoDeFatura`, sem novo valor de origem)
- **Onde:** `Domain/Financeiro/ContaPagar.cs:152-180, 206-235`
- **Problema:** `CriarParaFatura` não chama `SubstituirRateios`, contra a invariante "Ao menos um rateio é obrigatório" (`:777`), e nasce com `Origem = Manual` e sem evento. Em `CriarParcelas` com `quantidadeParcelas <= 1`, `dataAtual` é ignorado: conta única com vencimento em mês futuro fica Pendente, enquanto parcelada fica Futuro.
- **Impacto:** qualquer código que assuma `Rateios.Any()` quebra na conta da fatura (provavelmente intencional, mas não explícito).
- **Correção recomendada:** marcar o caso (`Origem = Fatura` ou flag) e aplicar a regra de Futuro também à conta única.

### ARQ-12 — FaturaCartao: reabrir pagamento perde o estado "Fechada"; no-ops silenciosos; competência sem validação
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (value object `Competencia` valida a competência na `FaturaCartao` e nos demais pontos que a recebem; `ReabrirPagamento(hoje)` volta para Fechada quando o fechamento já passou; `AtualizarDadosGerados` em fatura fechada/paga recalcula o total e devolve `false`, em vez de sair em silêncio; a fatura não exige mais total positivo)
- **Onde:** `Domain/Financeiro/FaturaCartao.cs:43-56, 62-75, 113-123, 148-159`; `Domain/Financeiro/FechamentoMensal.cs:106-118`; `Domain/Financeiro/MetaOrcamento.cs:45-65`
- **Problema:** `ReabrirPagamento` sempre volta para Aberta; `AtualizarDadosGerados` pode então re-datá-la. `AtualizarDadosGerados`/`AtualizarValorTotal` retornam em silêncio para Paga/Fechada. `ValorTotal > 0` impede fatura só de créditos. A competência "yyyy-MM" é validada em dois lugares com código copiado e não é validada em `FaturaCartao`.
- **Impacto:** estado de fatura inconsistente após estorno; validações duplicadas.
- **Correção recomendada:** value object `Competencia` (ano, mês, `Proxima()`, `ToString()`), usado também em `FaturaCartaoCompetencia`; `ReabrirPagamento` voltar para Fechada quando `DataFechamento` já passou.

### ARQ-13 — Identidade: `Familia` sem invariantes de membros; revogação de refresh token não idempotente
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (`Familia.AlterarPapelMembro`/`RemoverMembro` com a regra do último administrador; `RefreshToken.Revogar` idempotente; `ConviteFamilia.MarcarExpirado` só age em pendentes)
- **Onde:** `Domain/Identidade/Familia.cs:36-46`; `Domain/Identidade/MembroFamilia.cs:46`; `Domain/Identidade/RefreshToken.cs:44-48`; `Domain/Identidade/ConviteFamilia.cs:93`
- **Problema:** `Familia` não tem remover membro nem regra de "último administrador"; `AlterarPapel` é chamado direto no membro (`FamiliaAppService.cs:307`). `RefreshToken.Revogar` sobrescreve a data de revogação original. `MarcarExpirado` não checa status. (A parte de normalização de e-mail do mesmo achado está em LOG-18.)
- **Impacto:** invariantes de família dependem só da Application.
- **Correção recomendada:** mover `AlterarPapel`/`RemoverMembro` para `Familia` com a regra do último admin; `Revogar` idempotente.

### ARQ-14 — SharedKernel carrega infraestrutura e abstrações duplicadas
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (`LogHandler` removido; `SensitiveDataEnricher` foi para a Api; SharedKernel sem Serilog/Logging; eventos de domínio removidos com ARQ-15)
- **Onde:** `SharedKernel/ControleFinanceiro.SharedKernel.csproj:8-9`; `SharedKernel/Abstractions/LogHandler.cs:58-75`; `Domain/Events/IDomainEvent.cs:6`; `Domain/Events/DomainEventBase.cs:7-16`
- **Problema:** o kernel (e, por transitividade, o Domain) referencia Serilog e Microsoft.Extensions.Logging. `LogHandler` com correlationId cria um `CorrelationScope` vazio. Existem dois `IDomainEvent`. `DomainEventBase` cria um `IClock` estático privado que só embrulha `DateTime.UtcNow`.
- **Impacto:** dependências de infraestrutura no núcleo e abstrações redundantes.
- **Correção recomendada:** mover `SensitiveDataEnricher` para Api/Infrastructure, remover `LogHandler`, manter um só `IDomainEvent`, usar `DateTimeOffset.UtcNow` direto.

### ARQ-15 — Eventos de domínio existem só para log e são assimétricos
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (os eventos só alimentavam log: removidos junto com handlers e dispatcher)
- **Onde:** `Domain/Financeiro/Events/*.cs`; `Domain/Financeiro/ContaPagar.cs:137-148`; `Domain/Financeiro/ContaReceber.cs:122-123`; `Infra/Events/DomainEventDispatcher.cs`; `Infra/Events/Handlers/*` (ex.: `ContaPagarCriadaEventHandler.cs:12-20`); `Infra/Persistence/AppDbContext.cs:167-181`, `:155-160`
- **Problema:** os três handlers apenas logam (com descrição e valor). `ContaReceber` não tem evento de criação; estorno e cancelamento não geram evento; os efeitos reais são orquestrados à mão nos serviços. O dispatcher usa `dynamic` + reflexão a cada `SaveChangesAsync`, depois do save; exceção num handler futuro devolveria 500 com dado já gravado. O `SaveChanges` síncrono não despacha nem limpa eventos.
- **Impacto:** infraestrutura sem consumidor real e com semântica de falha indefinida.
- **Correção recomendada:** remover eventos, handlers e dispatcher até existir consumidor real (mais barato), ou usá-los para um efeito real e definir a semântica de falha.

### ARQ-16 — Registro de DI por convenção largo demais e com exceções manuais
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (a convenção registra só `*AppService`, `*CommandService` e `*QueryService`; os demais serviços de apoio são registrados explicitamente; teste resolve todos os controllers e ferramentas)
- **Onde:** `App/DependencyInjection.cs:19-25, 29-76`
- **Problema:** qualquer classe pública terminada em "Service"/"EventHandler" vira Scoped. Isso inclui `InMemoryFeatureFlagService` (também Singleton via `AddFeatureFlags`) e `LookupCacheService` (duas vezes). Helpers fora do sufixo precisam de registro manual.
- **Impacto:** lifetime errado passa despercebido (origem de PERF-05).
- **Correção recomendada:** restringir a `*AppService`/`*QueryService`/`*CommandService` e registrar o resto explicitamente; teste que resolve todos os controllers.

### ARQ-17 — Contracts referencia Domain e mistura dois padrões de enum
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (Contracts não referencia mais Domain; `TipoInvestimento`/`LiquidezInvestimento` próprios do contrato — mesmos nomes e valores no OpenAPI —, mapeados no `InvestimentoAppService`)
- **Onde:** `Contracts/ControleFinanceiro.Contracts.csproj:8`; único uso em `Contracts/Financeiro/Investimentos/InvestimentosContracts.cs:1`
- **Problema:** Cadastros duplica enums no contrato e mapeia à mão (ex.: ~30 linhas em `FormaPagamentoAppService.cs:205-233`), enquanto Investimentos expõe enums do domínio.
- **Impacto:** dependência indevida de Contracts em Domain.
- **Correção recomendada:** mover os dois enums de investimento para Contracts e remover a referência.

### ARQ-18 — Observabilidade: exportador OTLP aponta para localhost em produção; health checks decorativos
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (exportador OTLP só com endpoint configurado; tag `url.query` removida; health check decorativo de logging removido)
- **Onde:** `Api/appsettings.json:32-37` (não sobrescrito em `appsettings.Production.json:15-17`); `Api/Configuration/ObservabilityExtensions.cs:50,68-74`; `Api/Program.cs:122-123`
- **Problema:** salvo override por variável de ambiente (não visível no repositório), o exportador de traces tenta `localhost:4317` e falha em silêncio; métricas só têm exportador de console, desligado em produção. `url.query` é gravado como tag de trace. Os checks `self` e `logging` sempre retornam Healthy.
- **Impacto:** nenhuma métrica ou trace sai; query string inteira em trace.
- **Correção recomendada:** `OtlpEndpoint` vazio por padrão e exportador só quando configurado; remover a tag `url.query` e o check `logging`.

---

## 7. Clean code e boas práticas

### CC-01 — Erros de tipo e de faixa das ferramentas antigas viram "REGRA_NEGOCIO" com mensagem do .NET; schemas divergem do código
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #277 (leitor compartilhado `ArgumentosFerramenta`: aceita "6", "45,90", "15/12/2026" e devolve VALIDACAO com o campo para tipo/faixa inválidos; consultas e cadastros do agente migrados; schemas alinhados ao código — mês/ano opcionais, `comparar_meses` exige `mes1`/`mes2`, status `parcial` documentado)
- **Onde:** `App/FinanceAI/Agente/ExecutorFerramentas.cs:118`; ferramentas `BuscarContasAPagarTool`, `BuscarContasAReceberTool`, `BuscarGastosPorCategoriaTool`, `BuscarGastosPorMembroTool`, `BuscarMovimentacoesTool`, `BuscarResumoMensalTool`, `CompararMesesTool`, `BuscarFaturasCartaoTool`
- **Problema:** `GetValue<int>()` com `"6"` e `new DateOnly(ano, 13, 1)` lançam exceções em inglês que o executor classifica como regra de negócio. Schemas marcam `mes`/`ano` como `required` embora o código tenha padrão; `limite` só tem teto; status `parcial` é aceito mas não documentado; `DateOnly.TryParse` depende de cultura e ignora data inválida.
- **Impacto:** o modelo recebe mensagens técnicas do .NET como se fossem regra do sistema.
- **Correção recomendada:** leitor de argumentos compartilhado (int/decimal/data ISO tolerantes, com faixa) que lance `ErroFerramenta` de validação; alinhar `required` ao código.

### CC-02 — ContaPagar e ContaReceber (domínio) duplicam ~400 linhas; regex de parcela remove datas da descrição
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (regras de status e o regex de parcela em `ContaFinanceiraRegras`, compartilhado pelas duas entidades; o regex não remove mais datas da descrição. As entidades seguem separadas por mapearem tabelas distintas)
- **Onde:** `Domain/Financeiro/ContaPagar.cs:9-11, 445-452, 505-519, 555-588, 768-791`; `Domain/Financeiro/ContaReceber.cs:9-11, 281-343, 465-507`
- **Problema:** `Liquidar`, `Estornar`, `Cancelar`, `AtualizarValorLiquido`, `ValidarRateios`, `AjustarDescricaoParcela`, pausa/retomada e vínculo de conta contrária são cópias. O regex `\d{1,2}/\d{1,2}` apaga qualquer "n/m" da descrição.
- **Impacto:** "Ingresso show 10/12" em 3x vira "Ingresso show 1/3", "… 2/3", "… 3/3"; correções precisam ser feitas duas vezes.
- **Correção recomendada:** extrair um tipo interno compartilhado (valores + rateios) e remover só marcador no fim da string com total igual à quantidade de parcelas.

### CC-03 — Tratamento de exceção por texto da mensagem
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (as ferramentas de conciliação tratam exceções por tipo e devolvem `ErroFerramenta`; o executor mapeia `KeyNotFoundException`, `FormatException` e `InvalidCastException` por tipo)
- **Onde:** `App/FinanceAI/Tools/CriarItemConciliacaoTool.cs:169`, `IgnorarItemConciliacaoTool.cs:47`, `VincularItemConciliacaoTool.cs:59`, `IniciarConciliacaoBancariaTool.cs:98`, `IniciarConciliacaoFaturaTool.cs:107`
- **Problema:** filtros `when (ex.Message.Contains("conta") ...)` decidem o que é erro de negócio.
- **Impacto:** mudar o texto de uma mensagem no serviço muda o comportamento da ferramenta.
- **Correção recomendada:** capturar o tipo de exceção de validação dos serviços.

### CC-04 — Ferramentas redundantes e descrições que contradizem o protocolo novo
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (anotações MCP derivadas de `FerramentasSomenteLeitura`; `listar_meios_pagamento` removida; descrições das `listar_*` apontam para `carregar_contexto` e as `gerenciar_*` não mandam mais listar)
- **Onde:** `App/FinanceAI/Tools/ListarCategoriasTool.cs`, `ListarMeiosPagamentoTool.cs`, `ListarCartoesTool.cs`, `ListarContasBancariasTool.cs`, `ListarPessoasTool.cs:28` versus `App/FinanceAI/Agente/CarregarContextoTool.cs`; `Api/Mcp/McpServidor.cs:39-40`
- **Problema:** cinco listagens se sobrepõem a `carregar_contexto`; `listar_meios_pagamento` ainda instrui a buscar IDs antes de criar lançamento, o oposto do protocolo por nomes. No MCP as anotações são por prefixo de nome: `criar_`, `confirmar_`, `importar_`, `vincular_` saem sem `destructiveHint`, e `gerenciar_*` com ação `listar` sai como destrutiva.
- **Impacto:** mais definições por rodada (custo) e o modelo às vezes segue o fluxo antigo.
- **Correção recomendada:** remover as listagens cobertas pelo contexto (ou reduzir a uma `buscar_cadastro`) e declarar leitura/escrita na própria ferramenta.

### CC-05 — Duplicações relevantes no agente
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (`SaldoContasBancarias` para as três ferramentas de saldo — `buscar_saldo_atual` passou a aplicar o filtro `contaBancariaId`; `ItensFaturaAgente` para preview e confirmação de importação; `NomeArquivoGerado` para as `gerar_*`; `MetasOrcamentoEmAlerta` para os alertas de WhatsApp/e-mail/push, sem contar a conta consolidada da fatura; upload temporário único no `AgenteController`)
- **Onde:** cálculo de saldo em `App/FinanceAI/Tools/BuscarSaldoAtualTool.cs:34-45`, `BuscarResumoMensalTool.cs:73-97`, `ProjetarFluxoCaixaTool.cs:40-53`; ~60 linhas iguais entre `ImportarFaturaCartaoTool.cs` e `ConfirmarImportacaoFaturaCartaoTool.cs`; `SanitizeFileName` em 3 ferramentas `Gerar*`; consulta de metas/realizado em `AlertasVencimentoService.cs` e `AlertasEmailPushService.cs`; `PerguntarComArquivo` e `PerguntarStreamComArquivo` em `Api/Controllers/AgenteController.cs`
- **Problema:** a mesma regra em vários lugares já divergiu (filtros de status diferentes).
- **Impacto:** saldo calculado de três formas.
- **Correção recomendada:** serviço de saldo, helper de parsing de fatura, helper de nome de arquivo e método comum de upload.

### CC-06 — Sugestões por LLM na conciliação: lista sem limite, falha silenciosa e chamada dentro do upload
- **Severidade:** BAIXO · **Status:** Parcial no PR #277 (sugestões em lotes de 40, cada lote com log e fallback heurístico em caso de falha; confiança limitada a 0..1; o catch do auto-sugerir loga. Pendente: tirar a sugestão do request de upload, o que exige um job em segundo plano)
- **Onde:** `App/Conciliacao/ConciliacaoSugestaoService.cs:88-99, 175`; `App/Conciliacao/ConciliacaoFaturaAppService.cs:64, 69-97`
- **Problema:** todos os itens pendentes vão em um único prompt; com fatura grande a resposta pode truncar e todas as sugestões são descartadas. `AutoSugerirAsync` tem `catch` vazio e roda dentro do request de upload. `confianca` do LLM não é limitada a 0..1.
- **Impacto:** sugestões perdidas sem diagnóstico; upload mais lento.
- **Correção recomendada:** lotes de ~40, log no catch, limitar a confiança.

### CC-07 — Erros de domínio atribuídos ao campo errado
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (erros de domínio de conta bancária e forma de pagamento vão para o campo do request — `Nome` etc. — em vez de um campo genérico)
- **Onde:** `App/Cadastros/ContasBancarias/ContaBancariaAppService.cs:361-370`; `App/Cadastros/FormasPagamento/FormaPagamentoAppService.cs:145-148, 182-185`
- **Problema:** o campo padrão do erro é "Nome", inclusive para tipo inválido ou data do saldo inicial.
- **Impacto:** erro aparece no formulário sob o campo Nome.
- **Correção recomendada:** default "Request" como nos demais services.

### CC-08 — Emissão de sessão duplicada entre `AuthAppService` e `FamiliaAppService`
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (`SessaoEmissor` único, usado por `AuthAppService` e `FamiliaAppService`)
- **Onde:** `App/Identidade/AuthAppService.cs:182-213` e `App/Identidade/FamiliaAppService.cs:421-448`
- **Problema:** o mesmo método existe nos dois services. (As mensagens com encoding corrompido do mesmo achado estão em LOG-33.)
- **Impacto:** qualquer mudança na sessão precisa ser feita em dois lugares.
- **Correção recomendada:** extrair um `SessaoEmissor` usado pelos dois.

### CC-09 — Erro de permissão devolvido como 400 `VALIDATION_ERROR`
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (`ForbiddenException` → 403 `FORBIDDEN` na API e `PERMISSAO` no agente; API key recusada com 403 em perfil/alertas, chaves de API, configuração de LLM e família)
- **Onde:** `App/Identidade/ApiKeyAppService.cs:98-103`, `App/Identidade/FamiliaAppService.cs:383-388`, `App/FinanceAI/ConfiguracaoLlmAppService.cs:188`; contraste com `Forbid()` em `Api/Controllers/ApiKeysController.cs:39-40`
- **Problema:** "Apenas administradores..." sai como `ApplicationValidationException` → 400.
- **Impacto:** o frontend não distingue permissão de validação.
- **Correção recomendada:** `ForbiddenException` mapeada para 403 `FORBIDDEN` (some junto com SEG-02).

### CC-10 — Inconsistências REST pontuais
- **Severidade:** BAIXO · **Status:** Parcial (PR #281: `POST /planos/{id}/cancelar` e `POST /transferencias/{id}/cancelar` ao lado do `DELETE`; `POST` para conciliar/ignorar item de conciliação bancária ao lado do `PATCH`; `comparativo-mensal` responde 400 fora de 2..12 meses. Os aliases antigos (`DELETE` de cancelar e de `remover-da-fatura`, `PATCH` da conciliação) ficam até o frontend trocar as chamadas. `PATCH` de ativar/inativar em Pessoas foi mantido: é o padrão de todos os cadastros (pessoas, formas de pagamento, contas, cartões, contas gerenciais). `security/me` continua devolvendo `Mode` por compatibilidade; o frontend não usa o endpoint e a remoção fica com LIM-C49. Antes, Parcial no PR #277: `AnexosController` com `BadRequestResponse`; `RecorrenciasController` com `NotFoundResponse`; `[Authorize]` duplicado removido do `SecurityController`; validação única de `mesReferencia` no Dashboard. Pendente por depender do contrato com o frontend: alias `POST`/`DELETE` de `remover-da-fatura`, `DELETE` que cancela em Planos/Transferências e `PATCH` para ações; `security/me` ainda devolve `Mode`, só a usuários autenticados; `comparativo-mensal` limita `Meses` a 2..12 em vez de rejeitar)
- **Onde e problema:**
  - `Api/Controllers/ContasPagarController.cs:157-158`: a mesma ação responde a `POST` e `DELETE` em `{id}/remover-da-fatura`.
  - `RecorrenciasController.cs:28`: `NotFound()` sem corpo; `AnexosController.cs:41`: `BadRequest` com string crua.
  - `PlanosController.cs:85-95` e `TransferenciasController.cs:47-57`: `DELETE` que cancela e devolve 200 com corpo.
  - `PessoasController.cs:57,66` e `ConciliacoesController.cs:45,57`: `PATCH` para ações.
  - `DashboardController.cs:25-28`: validação de `mesReferencia` feita duas vezes; `comparativo-mensal` (`:136-144`) é o único sem validação.
  - `SecurityController.cs:12,19`: `[Authorize]` duplicado; devolve `authOptions.Value.Mode`, contrariando o comentário de `BootstrapController.cs:22`.
- **Impacto:** custo de manutenção e clientes com tratamento especial.
- **Correção recomendada:** padronizar ao tocar em cada controller; conferir o frontend antes de remover o alias `DELETE`/`POST`.

### CC-11 — Dois tokens de concorrência na mesma entidade
- **Severidade:** BAIXO · **Status:** Corrigido no PR #277 (`UpdatedAtUtc` deixou de ser token de concorrência em `ContaPagar` e `FaturaCartao`; fica só o `xmin`. Sem mudança relacional, sem migration)
- **Onde:** `Infra/Persistence/Configurations/ContaPagarConfiguration.cs:20`, `FaturaCartaoConfiguration.cs:14` (`UpdatedAtUtc.IsConcurrencyToken()`) + `Infra/Persistence/AppDbContext.cs:236-259` (`ConcurrencyStamp`)
- **Problema:** redundante; `ContaReceber` e `MovimentacaoFinanceira` só têm o stamp. Sem bug observado.
- **Impacto:** nenhum observado.
- **Correção recomendada:** manter só o `ConcurrencyStamp`.

---

## 8. Performance/otimização

### PERF-01 — Toda leitura de fatura executa sincronização completa, com escrita
- **Severidade:** ALTO · **Status:** Corrigido no PR #267 — leituras de fatura (lista, detalhe, itens) e os retornos de pagar/fechar/reabrir/estornar não sincronizam nem gravam. A sincronização roda no `SaveChanges` (`AppDbContext` → `FaturaCartaoSincronizador`) quando há compra de cartão incluída/alterada/excluída (cartão, vencimento, valor ou status) ou mudança de dia de fechamento/vencimento do cartão, e só para as competências afetadas (inclusive a competência anterior de compra movida). Itens e contagem são filtrados no banco pelo intervalo de vencimentos da competência (`FaturaCartaoCompetencia.IntervaloDeVencimentos`). Fatura Aberta que fica sem itens e sem referências é excluída. Persistir `FaturaCartaoId`/competência no item continua pendente em INT-06. Faturas gravadas antes desta mudança refletem a última sincronização feita por GET; `FaturaCartaoAppService.SincronizarAsync` (completa) continua disponível
- **Onde:** `App/Financeiro/Faturas/FaturaCartaoAppService.cs:28,238,297,393,438,478,651` chamando `:540-644`; `:713-746`; `:800-805`
- **Problema:** `SincronizarFaturasAsync` carrega com tracking todas as ContasPagar de cartão do workspace (todo o histórico) e todas as faturas, recalcula em memória e pode gravar, em cada GET de lista, detalhe e itens. `ObterPorIdAsync` é chamado de novo ao final de pagar/fechar/reabrir/estornar. `ListarItensAsync` e `CarregarQuantidadeItensAsync` também trazem todas as compras do cartão para filtrar em memória.
- **Impacto:** custo cresce linearmente com o histórico em toda abertura de tela. Dois GETs simultâneos numa competência nova tentam inserir a mesma `FaturaCartao`; o índice único `(CartaoId, Competencia)` faz um deles responder 500.
- **Correção recomendada:** sincronizar apenas nos comandos que alteram compras de cartão (ou num job), e só as competências afetadas; persistir `FaturaCartaoId`/competência no item (ver INT-06) para filtrar no banco.

### PERF-02 — Consultas que carregam o histórico inteiro a cada requisição (importações e dashboards)
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #281 (comparativo mensal agrupa por ano/mês no banco; itens importados só os não materializados; projeção de recorrências só com as contas da janela mais o modelo de cada regra; previsão heurística filtra o histórico pelas chaves de aprendizado/série e por janela de datas; aprovação pré-carrega as séries existentes numa consulta e carrega as contas do cartão só no intervalo de vencimentos)
- **Onde:** `App/ImportacoesWhatsapp/HeuristicPredictionService.cs:158-181` (via `ImportacaoWhatsappQueryService.cs:190-191`); `App/Dashboard/DashboardDbHelpers.cs:150-205` e `246-256`; `App/Dashboard/DashboardComparativoMensalService.cs:27-39`; `App/ImportacoesWhatsapp/ImportacaoWhatsappAprovacaoService.cs:240-258` e `521-524`
- **Problema:** o detalhe da importação recarrega e faz parse do JSON de todos os itens de cartão já aprovados da família, e é devolvido após cada confirmar/rejeitar item (80 itens = 80 vezes). Fluxo de caixa e central de previsão carregam todos os itens importados confirmados e todas as contas de regras ativas, sem janela de datas. Comparativo mensal materializa entidades completas de até 12 meses. Aprovação faz um `AnyAsync` por parcela e carga rastreada de todas as contas dos cartões.
- **Impacto:** latência cresce com o tempo de uso; tolerável hoje, segundos por clique em 2–3 anos.
- **Correção recomendada:** filtrar histórico pelas chaves de aprendizado/série dos itens atuais; `GroupBy` no banco no comparativo; limitar por data nas projeções; pré-carregar chaves de série numa consulta.

### PERF-03 — Agente: histórico inteiro carregado a cada turno e saídas de ferramenta sem teto
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #281 (o turno carrega só as últimas mensagens da conversa; saída de ferramenta acima de 12 mil caracteres vira `{sucesso, truncado, aviso: "use filtros", parcial}`, inclusive o que é gravado em `AiToolCall`)
- **Onde:** `App/FinanceAI/FinanceAgentService.cs:217-221` (`Include(c => c.Mensagens)`), `:113-114`; `App/FinanceAI/Agente/ExecutorFerramentas.cs`
- **Problema:** todas as mensagens da conversa são carregadas para usar 24; a saída de uma listagem sem paginação (`ListarPessoasTool`, compras planejadas, `buscar_movimentacoes`) entra inteira no contexto da rodada e é gravada inteira em `AiToolCall` (o corte de 3.000 caracteres só vale para histórico).
- **Impacto:** conversa longa no WhatsApp fica cada vez mais lenta; uma listagem grande consome dezenas de milhares de tokens por rodada.
- **Correção recomendada:** carregar só as últimas N mensagens; truncar saída de ferramenta (ex.: 12 mil caracteres) com aviso "use filtros"; paginar as listagens.

### PERF-04 — `PageSize` sem limite superior em toda listagem paginada
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #281 (`PageRequest.Normalizar` com teto de 1.000 itens, usado por `NormalizedPageSize` e `PagedResult.Create`; o teto é 1.000 e não 200 porque o frontend popula selects com `pageSize` até 1.000; Investimentos normaliza página e tamanho — Planos e Transferências já limitavam a 100)
- **Onde:** `Contracts/Common/PageRequest.cs:9`; `Contracts/Common/PagedResult.cs:12`; `App/Common/Pagination/QueryableExtensions.cs:30-31`. (`CursorPageRequest.cs:10` limita a 200; `InvestimentoListQuery`, `PlanoListQuery` e `TransferenciaListQuery` nem herdam de `PageRequest`.)
- **Problema:** `NormalizedPageSize` só trata `< 1`.
- **Impacto:** `GET /api/v1/contas-pagar?pageSize=1000000` materializa a tabela inteira do tenant; um único cliente derruba a instância.
- **Correção recomendada:** `Math.Clamp(PageSize, 1, 200)` em `NormalizedPageSize` e em `PagedResult.Create` (verificar se o frontend usa pageSize alto para popular selects).

### PERF-05 — `LookupCacheService` é Scoped: não cacheia entre requisições e abre um DbContext extra por lookup
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #281 (status de conta/movimentação em `IMemoryCache`, compartilhado entre requisições; formas de pagamento e contas gerenciais lidas pelo `dbContext` da requisição e memorizadas por workspace na própria requisição; nenhum DbContext extra)
- **Onde:** `App/DependencyInjection.cs:19`; `App/Common/Cache/LookupCacheService.cs:19, 36, 225-227, 329-332, 383-386`
- **Problema:** a classe guarda cache em campo de instância com expiração de 30 minutos, mas é `AddScoped`. Cada primeiro acesso cria novo escopo e novo `AppDbContext` para ler a tabela inteira.
- **Impacto:** uma listagem abre até 3 conexões adicionais e não reaproveita nada; os `Refresh*Async` de `FormaPagamentoAppService.cs:153/189` são inócuos; 4 classes internas quase idênticas (~210 linhas).
- **Correção recomendada:** `IMemoryCache` com chave por workspace e invalidação nos CRUDs (hoje `ContaGerencialAppService` não invalida nada), ou remover a camada e consultar o `dbContext` da requisição.

### PERF-06 — N+1 e consultas em sequência no módulo financeiro
- **Severidade:** BAIXO · **Status:** Corrigido no PR #281 (Planos e Transferências listam numa única consulta projetada, com desempate por `Id`; removidas as consultas de movimento econômico em `ContaPagarSharedHelper`, `ContaPagarLiquidacaoService` e `ContaPagarRecorrenciaService`. Detalhe de conta, fechamento mensal e recorrências ficam como estão, como a recomendação indica, até aparecerem em medição)
- **Onde:** `App/Financeiro/Transferencias/TransferenciaAppService.cs:93-98` e `Planos/PlanoAppService.cs:82-87` (uma consulta por item, até 100 por página); `ContasPagar/ContaPagarRecorrenciaService.cs:273-279,312-318`; `ContaPagarSharedHelper.cs:421-426`; `ContaPagarLiquidacaoService.cs:270-271`; `ContaPagarQueryService.cs:364-425` (~12 consultas por detalhe, após todo comando); `Fechamentos/FechamentoMensalAppService.cs:68-80` (~16 agregações); `Recorrencias/RecorrenciaAppService.cs:103-135` (pagina em memória)
- **Problema:** consultas por item e sequências longas de consultas por requisição.
- **Impacto:** latência desnecessária em listagens e detalhes.
- **Correção recomendada:** projetar a lista numa única consulta com join em Transferência/Plano; remover as consultas de movimento econômico (código morto, ver seção 10); demais só se aparecerem em medição.

### PERF-07 — `liquidar_lancamento` carrega até 1000 candidatos em memória
- **Severidade:** BAIXO · **Status:** Corrigido no PR #281 (busca em duas fases: primeiro na janela de ±60 dias do vencimento, depois fora dela só se nada casar; filtro de cartão no banco; no máximo 300 candidatos)
- **Onde:** `App/FinanceAI/Agente/Operacoes/LiquidarLancamentoOperacao.cs` (`MaximoCandidatos = 1000`, subconsulta de soma por linha)
- **Problema:** a seleção por similaridade é feita em memória sobre até 1000 contas abertas.
- **Impacto:** família com muitas recorrências futuras paga essa consulta a cada tentativa de baixa.
- **Correção recomendada:** filtrar antes por tipo, janela de vencimento e termo da descrição.

### PERF-08 — Retry automático de POST ao provedor de LLM
- **Severidade:** BAIXO · **Status:** Corrigido no PR #281 (`RetryPolicyLlm`: uma única nova tentativa, só para falha de rede, 429 ou 529, nos clientes de LLM e de transcrição; a bridge do WhatsApp mantém a política anterior)
- **Onde:** `Infra/FinanceAI/HttpResiliencePolicies.cs`
- **Problema:** 3 tentativas em 5xx para chamada não idempotente e cobrada.
- **Impacto:** resposta gerada e cobrada, mas perdida por 502, é refeita até 3 vezes dentro de um laço de até 15 rodadas.
- **Correção recomendada:** 1 retry só para 429/529/timeout de conexão.

### PERF-09 — Endpoint de pendentes do Muse sem `Take` e resposta sem limite de tamanho
- **Severidade:** BAIXO · **Status:** Corrigido no PR #281 (pendentes limitados a 10 por consulta, em ordem estável; `CompletionJson` limitado a 256 KB; o cliente tem orçamento total de 180 s e falha com 503 quando ele acaba)
- **Onde:** `Api/Controllers/MuseLlmController.cs:50-55,97`; `Infra/FinanceAI/MuseLlmClient.cs:30,70-103`
- **Problema:** lista todas as solicitações pendentes da família com o `RequestJson` completo; `CompletionJson` só é validado como desserializável. `MuseLlmClient` segura a requisição HTTP do usuário por até 120 s por rodada.
- **Impacto:** worker parado recebe um payload grande de uma vez; com 15 rodadas, ultrapassa qualquer timeout de proxy.
- **Correção recomendada:** `Take(10)` ordenado por criação, ignorar expiradas, limitar tamanho da resposta.

### PERF-10 — `WhereIn` com mais de 50 valores usa Join com coleção em memória, testado só em LINQ-to-Objects
- **Severidade:** BAIXO · **Status:** Corrigido no PR #281 (`WhereIn` usa sempre `Contains`, traduzido para `= ANY(@p)` no PostgreSQL; teste contra o banco real com 60 valores)
- **Onde:** `App/Common/Extensions/QueryableExtensions.cs:34-39`; teste em `tests/ControleFinanceiro.Application.Tests/Common/Extensions/QueryableExtensionsTests.cs:30-35`
- **Problema:** o ramo "lista grande" faz `query.Join(valueList.AsQueryable(), …)`; não foi verificado se o provider traduz esse Join. A sobrecarga anulável (linhas 42-66) não tem esse ramo.
- **Impacto:** risco de exceção de tradução com mais de 50 IDs (ex.: `ImportacaoWhatsappSharedHelper.cs:48`).
- **Correção recomendada:** remover o ramo e usar sempre `Contains`, ou cobrir com teste de integração.

### PERF-11 — Índices de `contas_pagar` pouco úteis para o padrão de consulta
- **Severidade:** BAIXO · **Status:** Corrigido no PR #281 (migration `IndicesContasPagarPorFamilia`: troca os índices isolados de `DataVencimento`, `DataEmissao`, `Descricao` e `(StatusContaId, DataVencimento)` por `(FamiliaId, DataVencimento)`, `(FamiliaId, StatusContaId, DataVencimento)` e `(FamiliaId, DataEmissao)`; só índices)
- **Onde:** `Infra/Persistence/Configurations/ContaPagarConfiguration.cs:43-64`, `:114-120`; `Infra/Persistence/AppDbContext.cs:276-277`
- **Problema:** ~17 índices na tabela mais escrita, quase todos de coluna única sem `FamiliaId` à frente. `HasIndex(Descricao)` (`:62`) é b-tree, não serve para busca por trecho.
- **Impacto:** irrelevante no volume atual; custo de escrita nas importações em lote.
- **Correção recomendada:** quando houver volume, trocar por `(FamiliaId, DataVencimento)` e `(FamiliaId, StatusContaId, DataVencimento)` e remover os isolados. Não é prioridade.

---

## 9. Testes e CI

### TST-01 — Isolamento de tenant via HTTP só é testado para `Pessoas`
- **Severidade:** ALTO · **Status:** Corrigido no PR #282 (`Identidade/TenantIsolationRotasTests`: cenário completo na família A e família B real por SelfJwt; 17 leituras por id → 404, 24 listagens/dashboards sem nenhum id de A, 17 escritas → 404 sem alterar A, upload de anexo → 404; `TenantIsolationServicosTests` para `ExecuteUpdate` e `IgnoreQueryFilters`; `TenantQueryFilterModelTests` exige filtro + índice por `FamiliaId` em toda `ITenantEntity` e justificativa para entidade com `FamiliaId` fora do filtro. Achou bug: `InvestimentoAppService` respondia 400 para investimento de outra família/inexistente; agora 404)
- **Onde:** `tests/ControleFinanceiro.Api.Tests/Identidade/TenantIsolationTests.cs:38-76`; `tests/ControleFinanceiro.Infrastructure.Tests/Persistence/TenantAndRefreshSecurityTests.cs:11-37`
- **Problema:** não existe teste em que o usuário da família B tenta ler ou agir sobre conta, fatura, movimentação, transferência, investimento, plano, conciliação, importação ou anexo da família A, nem teste de dashboard com duas famílias. Sem teste de `ExecuteUpdate/ExecuteDelete` nem de serviços com `IgnoreQueryFilters`.
- **Impacto:** uma query nova com `IgnoreQueryFilters()` ou um endpoint que busca por ID em tabela sem `FamiliaId` vaza dados e a suíte fica verde. O filtro global está validado para 1 de ~40 entidades.
- **Correção recomendada:** `[Theory]` que cria o cenário completo na família A e percorre uma tabela de rotas com token da família B esperando 404/lista vazia; teste de modelo que afirma que toda `TenantEntity` tem query filter.

### TST-02 — Gate de 80% é inflado: ~7.900 linhas de código de produto excluídas da cobertura
- **Severidade:** ALTO · **Status:** Corrigido no PR #282 (exclusões do FinanceAI removidas de `coverlet.runsettings`; medido com as quatro suítes, já com o develop do PR #279: 83,2% de linhas e 67,9% de ramos; gate do CI em 83/67 como catraca)
- **Onde:** `coverlet.runsettings:14`
- **Problema:** são 21 + 58 arquivos (7.876 linhas, ~16% do src) em `App/FinanceAI/*.cs` e `App/FinanceAI/Tools/*.cs`, inclusive as ferramentas que gravam dados financeiros. Contradiz `docs/IMPLEMENTATION_PLAN_2026_09.md:13`.
- **Impacto:** os 82,3% reportados não dizem nada sobre o caminho pelo qual o agente/MCP altera lançamentos; a margem real do gate é desconhecida.
- **Correção recomendada:** remover as duas exclusões, medir o número real e, se cair abaixo de 80%, baixar o threshold temporariamente para o valor medido (catraca: só sobe). Priorizar testes das ferramentas de escrita.

### TST-03 — Migrations nunca são executadas em banco nos testes nem no CI
- **Severidade:** ALTO · **Status:** Corrigido no PR #282 (`Persistence/MigrationsEmBancoVazioTests`, PostgreSQL: `MigrationStartupService` aplica todas as migrations num banco vazio, sem pendências e sem `HasPendingModelChanges`, e as colunas do banco migrado batem com as do `EnsureCreated`; `Migrate` → `Migrate(0)` → `Migrate` exercita o `Down`)
- **Onde:** `tests/ControleFinanceiro.Api.Tests/Infrastructure/CustomWebApplicationFactory.cs:118,160-161,174`; `tests/ControleFinanceiro.Infrastructure.Tests/Persistence/AppDbContextModelTests.cs:26-36`; `.github/workflows/ci.yml`
- **Problema:** o Postgres do CI é criado a partir do modelo (`EnsureCreated`), não das migrations. SQL manual, ordem, `Down` e diferenças entre snapshot e migrations não são exercitados. `MigrationStartupService` tem 0% de cobertura.
- **Impacto:** migration com SQL inválido passa em todo o CI e só falha em produção, em background (ver ARQ-08).
- **Correção recomendada:** passo `dotnet ef database update` no job de teste, ou teste que faz `Database.MigrateAsync()` num banco vazio e depois confere `HasPendingModelChanges()`.

### TST-04 — Suíte de API recria o banco inteiro a cada teste e roda 100% sequencial
- **Severidade:** ALTO · **Status:** Corrigido no PR #282 (schema criado uma vez por fábrica no `CreateHost`; reset por `TRUNCATE ... RESTART IDENTITY CASCADE` preservando seeds, histórico de migrations e chaves do Data Protection; `EnsureCreated` fora do `ConfigureServices`; `DbGate` removido; paralelismo por classe ligado. A `Api.Tests` passou de ~8–10 min para ~3 min)
- **Onde:** `tests/ControleFinanceiro.Api.Tests/Infrastructure/CustomWebApplicationFactory.cs:152-167`, `:116-118`, `:122-125`, `:21`, `:182-193`; `tests/ControleFinanceiro.Api.Tests/AssemblyInfo.cs:6`
- **Problema:** `EnsureDeleted` + `EnsureCreated` chamado 405 vezes em 521 testes; schema criado 2x por classe (72 classes com `IClassFixture` + 14 `new`); paralelismo desligado com justificativa obsoleta. `DbGate` é redundante; `EnsureCreatedWithRetryAsync` é código morto e nenhum "WithRetry" faz retry.
- **Impacto:** execução local de ~10 min em SQLite; pior em Postgres no CI. É o maior custo do pipeline.
- **Correção recomendada:** (1) reset por `TRUNCATE ... RESTART IDENTITY CASCADE` (ou Respawn) + re-seed de status; (2) remover o `EnsureCreated` de dentro de `ConfigureServices`; (3) reativar paralelismo por classe e remover `DbGate`.

### TST-05 — Testes que só verificam status HTTP em regras financeiras
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #282 (recorrências com valor/data/status/quantidade e propagação às futuras; ordenação conferida nas listagens; o teste de fatura fechada agora tenta o PUT e confere que nada mudou; workers, dashboards e webhook de imagem com assert do efeito gravado)
- **Onde (exemplos verificados):** `tests/…/Financeiro/ContasPagarRecorrenciaTests.cs:46-61`, `:64-91`; `tests/…/Financeiro/ContasReceberRecorrenciaTests.cs:46-79`; `tests/…/Cadastros/ContasGerenciaisListarTests.cs:155-306`; `FormasPagamentoListarTests.cs:126,189`; `tests/…/Financeiro/FaturasBloqueioEPaginacaoTests.cs` (teste que termina em `:113`; comentário em `:107-111`); `tests/…/Dashboard/DashboardResponsaveisEPrevisaoTests.cs`; `DashboardControllerTests.cs:999`; `tests/…/Importacoes/ImportacoesWhatsappBranchesTests.cs:82-98`; `tests/…/BackgroundServices/BackgroundWorkersTests.cs:61-97`
- **Problema:** 124 de 1.167 testes têm como único assert status/não-nulo; ~75 são 401/403/404 legítimos, os demais (~45) sobem cobertura sem proteger comportamento. `AtualizarContaPagar_QuandoFaturaFechada_DeveRetornar400` não tenta atualizar nada. Os testes de workers passam mesmo se a iteração falhar.
- **Impacto:** um bug que inverta a ordenação ou não propague o novo valor às ocorrências futuras passa.
- **Correção recomendada:** asserts de ordenação (`BeInAscendingOrder`), de valor/status/quantidade nas recorrências, renomear ou apagar o teste de fatura fechada, assert sobre efeito nos workers.

### TST-06 — Lacunas de cobertura em regras financeiras críticas
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #282 (fronteiras de `FaturaCartaoCompetencia`, 21 testes de operações de `ContaPagar`, `LocalAnexoFileStorage` e ciclo de vida de anexos pela API, `RequireFamiliaIdFilter`, resumo financeiro da pessoa, pagamento concorrente da mesma fatura, `LlmApiKeyProtector`, `WhatsappOutboundService`, `GoogleTokenValidator`, `DocumentReaderService`, `ContentGenerationService` e `SugerirAsync` da conciliação; liquidação acima do saldo após parcial já tinha teste do INT-32. Achou bug: `id_token` do Google malformado gerava 500; agora 401. Seguem perto de 70%: `ContaPagarQueryService`, `ImportacaoWhatsappRevisaoService` e `ContaGerencialLancamentoValidator`)
- **Onde / o que falta:**
  - `FaturaCartaoCompetencia.Calcular`: `tests/…/Domain.Tests/Financeiro/FaturaCartaoCompetenciaTests.cs:9-12` não tem compra no próprio dia do fechamento, virada dezembro→janeiro, nem fechamento/vencimento 29–31 em mês curto; `CalcularPorDataVencimento` tem só 2 casos.
  - `ContaPagar` (792 linhas, 22 métodos públicos, 25 `throw`): 13 testes; sem teste para `Cancelar`, `AtualizarValorLiquido`, pausa/retomada de recorrência, `VincularFaturaCartao`, `CriarParcelasCartaoImportadas`, `VincularContaContraria`. `ContaReceber` (508 linhas) tem 26.
  - `PdfFaturaParser` 29,2%; `ConciliacaoBancariaSugestaoService` 46,2%; `ContaPagarQueryService` 68,5%; `ImportacaoWhatsappRevisaoService` 68,4%; `ContaGerencialLancamentoValidator` 64,8%.
  - 0%: `AnexoAppService`/`AnexosController`/`LocalAnexoFileStorage`, `PrivacidadeController`, `PessoaResumoFinanceiroService`, `GoogleTokenValidator`, `WebPushService` (0,8%), `DocumentReaderService`, `WhatsappOutboundService`, `ContentGenerationService` (1%). `LlmApiKeyProtector` 16,6%, `RequireFamiliaIdFilter` 36,3%, `InternalApiKeyAttribute` 47,2%.
  - Sem teste de liquidação acima do saldo após baixas parciais via tela e nenhum teste de concorrência em pagamento de fatura.
- **Problema:** regras críticas e superfícies de segurança sem teste.
- **Impacto:** regressões nessas áreas não são detectadas (vários achados deste documento estão nelas).
- **Correção recomendada:** priorizar fronteiras de competência, Anexos + filtros de auth, `ContaPagar` no domínio, `PdfFaturaParser`.

### TST-07 — CI compila duas vezes, sem cache, sem cancelamento e com "security scan" que não falha em erro
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #282 (job único de build e teste, cache NuGet, `concurrency` com `cancel-in-progress`, `timeout-minutes`, `permissions: contents: read`, actions fixadas por SHA; job `security` roda `scripts/vulnerability-gate.ps1` sobre a `.sln` e falha com exit code, `problems` ou severidade >= High)
- **Onde:** `.github/workflows/ci.yml:10-25`, `:27-72`, `:14-19,53-58,93-98`, `:63-68`, `:100-109`; `scripts/coverage-gate.ps1:27`; `Directory.Build.props:9-18`
- **Problema:** (1) o job `build` não entrega nada ao `test`; (2) cada job faz restore do zero; (3) pushes seguidos rodam pipelines completos em paralelo; (4) no job `security`, `$LASTEXITCODE` nunca é checado e só `src/` é varrido; (5) sem `permissions: contents: read`, `concurrency` e `timeout-minutes`; actions por tag móvel.
- **Impacto:** pipeline mais lento que o necessário; job de segurança pode ficar verde com o comando falhando.
- **Correção recomendada:** remover o job `build` (ou unificar no `test` em Release); cache NuGet; `concurrency` com `cancel-in-progress`; `timeout-minutes: 30`; `permissions: contents: read`; checar exit code e rodar sobre a `.sln`.

### TST-08 — Duplicação pesada de setup e DTOs locais nos testes de API
- **Severidade:** MÉDIO · **Status:** Parcial (PR #282): `Infrastructure/ApiTestClient` com os DTOs de Contracts e os helpers duplicados (6 `CriarCompraCartaoAsync`, 4 `CriarContaBancariaAsync`, 4 `CriarContaGerencialAsync`) delegando para ele; os testes reescritos neste PR usam os records de Contracts. Faltam os ~70 POSTs inline de conta a pagar e os records locais restantes, a migrar quando cada arquivo for alterado, como a própria recomendação propõe
- **Onde:** 24 declarações de records privados de resposta; helpers repetidos — `CriarCompraCartaoAsync` (4x, ex.: `FaturasBloqueioEPaginacaoTests.cs:159-188`), `CriarContaGerencialAsync` (4x), `CriarContaPagarAsync` (3x), `CriarContaBancariaAsync` (3x), `CriarCompraPlanejadaAsync` (3x); 72 `PostAsJsonAsync("/api/v1/contas-pagar", new { ... })` inline; padrão reset + client + seed copiado em ~400 testes
- **Problema:** os testes usam objetos anônimos e records locais em vez dos DTOs de `ControleFinanceiro.Contracts`.
- **Impacto:** renomear um campo do contrato não quebra a compilação dos testes, só o runtime; um campo obrigatório novo em conta a pagar = 72 edições.
- **Correção recomendada:** `ApiTestClient`/extensões em `Api.Tests/Infrastructure` usando os records de Contracts; classe base com reset + seed. Migrar aos poucos.

### TST-09 — Só 3 testes exigem Postgres; o resto cai em SQLite silenciosamente
- **Severidade:** BAIXO · **Status:** Corrigido no PR #282 (`TestDatabaseProvider` registra o provider escolhido, não tem senha padrão e, com `CI=true` ou `CF_TEST_REQUIRE_POSTGRES=1`, falha se o PostgreSQL estiver indisponível ou com `CF_TEST_FORCE_SQLITE=1`)
- **Onde:** `tests/ControleFinanceiro.Api.Tests/Infrastructure/CustomWebApplicationFactory.cs:46-70` (senha default em `:56`); `FinanceInsightsServiceTests.cs:38,56`; `FinanceToolsQueryTests.cs:16`
- **Problema:** sem Postgres local, a suíte passa em SQLite, que não reproduz `decimal` em ORDER BY/SUM, case-sensitivity de `LIKE/ILIKE`, `ExecuteUpdate` com tipos do provider nem transação serializável. Não há aviso do provider usado.
- **Impacto:** verde local com bug que só o CI pega; se o service container cair, o CI passaria em SQLite sem ninguém notar.
- **Correção recomendada:** logar o provider usado e falhar se `CI=true` e Postgres indisponível.

### TST-10 — `scripts/quality-gate.ps1` tem verificação de vulnerabilidade inócua e numeração quebrada
- **Severidade:** BAIXO · **Status:** Corrigido no PR #282 (`scripts/quality-gate.ps1` removido; a verificação de vulnerabilidade virou `scripts/vulnerability-gate.ps1`, usada pelo CI; `coverage-gate.ps1` é o gate de cobertura)
- **Onde:** `scripts/quality-gate.ps1:18,22,30,38,47,55`; `:48-52`; `:19`
- **Problema:** `dotnet list package --vulnerable` retorna 0 mesmo com vulnerabilidades, então o passo 5 não verifica nada. O script mata qualquer processo `ControleFinanceiro.Api` da máquina e não é usado pelo CI.
- **Impacto:** falsa sensação de verificação.
- **Correção recomendada:** reutilizar a lógica do CI ou apagar o script e documentar `coverage-gate.ps1` como único gate.

### TST-11 — `coverage-gate.ps1` mede só linhas; cobertura de ramos está em 68,3%
- **Severidade:** BAIXO · **Status:** Corrigido no PR #282 (`coverage-gate.ps1` lê `summary.branchcoverage` e reprova abaixo de `-BranchThreshold`; CI em 67%)
- **Onde:** `scripts/coverage-gate.ps1:86-97`; `TestResults/coverage-report/Summary.txt`
- **Problema:** em código financeiro os bugs moram nos ramos; 1/3 dos ramos nunca executa e o gate não olha.
- **Impacto:** ramos de regra financeira sem proteção.
- **Correção recomendada:** ler também `summary.branchcoverage` e travar no valor atual (ex.: 65) como catraca.

### TST-12 — `.editorconfig` mínimo e `AnalysisLevel=latest` sem `AnalysisMode`
- **Severidade:** BAIXO · **Status:** Corrigido no PR #282 (Central Package Management em `Directory.Packages.props` com pinning transitivo, que também leva o pin de `Microsoft.Bcl.Cryptography`; `AnalysisMode` explícito; `.editorconfig` com convenções de C# e sem forçar LF; CA2016 vale no build)
- **Onde:** `.editorconfig:1-9`; `Directory.Build.props:3-6`, `:20`
- **Problema:** sem regras C#, o `TreatWarningsAsErrors` só pega o conjunto default; `end_of_line = lf` conflita com dev em Windows (vários arquivos têm BOM). `PackageReference` de `Microsoft.Bcl.Cryptography` em `Directory.Build.props` entra em todos os projetos; versões repetidas nos 4 csproj de teste.
- **Impacto:** inconsistência de estilo e de versões.
- **Correção recomendada:** adotar Central Package Management quando for mexer em versões; opcional.

---

## 10. Limpeza de arquivos

### LIM-01 — Artefatos de cobertura commitados (24 MB) com caminhos da máquina do dev
- **Severidade:** MÉDIO · **Status:** Corrigido (branch `claude/limpeza-backend`) — `coverage-results/` removido do índice (4 arquivos, ~24 MB) e adicionado ao `.gitignore`; conferido que `ci.yml`, `scripts/*.ps1`, `Dockerfile` e os `.csproj` não leem a pasta. O histórico do git continua com os arquivos
- **Onde:** `coverage-results/*/coverage.cobertura.xml` (4 arquivos versionados); `.gitignore:5-6`
- **Problema:** nada referencia a pasta (scripts, CI, docs: zero ocorrências). Os números ali são de outra época. `.gitignore` ignora `TestResults/` e `coverage/`, mas não `coverage-results/`.
- **Impacto:** incham o clone e o contexto de build do Docker.
- **Correção recomendada:** `git rm -r coverage-results` e adicionar `coverage-results/` ao `.gitignore`.

### LIM-02 — `README.md` desatualizado em quase todos os pontos factuais
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276
- **Onde:** `README.md:3-4` (badges de outro repositório/workflow e serviço de cobertura inexistente); `:10-12` (ASP.NET Core 9 / EF Core 9 / SQL Server — o código é .NET 10 + PostgreSQL); `:23`; `:36` ("kontratos"); `:57` (connection string `CFLocalDB` não existe); `:61` (`/swagger/v1` não é rota; `Api/Program.cs:251-254`); `:67` ("SonarQube integrado")
- **Problema:** quem seguir o README configura SQL Server e procura um pipeline que não existe. Faltam as variáveis `CF_TEST_POSTGRES`/`CF_TEST_FORCE_SQLITE`/`CF_UPDATE_OPENAPI`, a dependência de Python/Tesseract/pypdf, `Auth:Mode` e o deploy.
- **Impacto:** onboarding (humano ou automatizado) com premissas erradas.
- **Correção recomendada:** reescrever em 1 página com stack real, como rodar local, variáveis de teste, atualização de `contracts/openapi.json`, gate de cobertura e deploy.

### LIM-03 — Sonar documentado e configurado, mas não existe no pipeline
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (`SONARQUBE.md`, `sonar-project.properties` e o formato `opencover` removidos; as menções restantes estão só em `docs/archive/`)
- **Onde:** `SONARQUBE.md`; `sonar-project.properties`; `README.md:67`; `docs/02_MVP_FECHAMENTO.md:14,30,34`; `docs/00_PROGRESS.md`; `docs/00_BOOTSTRAP_BACKEND.md:30`; `coverlet.runsettings:10-11`
- **Problema:** `ci.yml` não tem nenhum passo de Sonar. O `SONARQUBE.md` mostra workflow com .NET 9, um step YAML inválido com dois `run:` (`:63-65`) e conteúdo diferente do arquivo real.
- **Impacto:** documentação e configuração de algo que não roda; o formato `opencover` dobra o I/O do coverage sem uso.
- **Correção recomendada:** decidir; para dev solo com gate local + CI, remover `SONARQUBE.md`, `sonar-project.properties`, o formato `opencover` e as menções.

### LIM-04 — `docs/` é log de execução, com estados "em implementação/pendente" já superados
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #276 (ver LIM-D30 a LIM-D43)
- **Onde:** `docs/IMPLEMENTATION_PLAN_2026_09.md:23-38`; `docs/00_PROGRESS.md:7,9,11,12,16`; `docs/02_MVP_FECHAMENTO.md:20,35`; `docs/PLATFORM_IMPLEMENTATION.md:4,28-31`; `docs/CONCILIACAO_FATURA_20260915.md:3`; `docs/RECORRENCIA_CICLO_20260912.md`; `docs/NEG07_CASH_HEALTH.md`; `docs/NEG08_ANOMALIES.md`; `docs/BRADESCO_OCR_IMAGEM_20260925.md`; `docs/FATURAS_MULTIBANCO_20260925.md`; `docs/01_ESTRATEGIA_DE_TESTES_BACKEND.md:5-13,23-24`; `docs/00_BOOTSTRAP_BACKEND.md:25`; `docs/99_PROGRESS_TEMPLATE.md`
- **Problema:** tabelas de estado defasadas (itens "pendentes" que já estão no código), stack antiga (.NET 9, SQLite como banco de integração, `X-Debug-User`, Auth0, `-m:1`), branches de trabalho antigas, SHAs de baseline e contagens de testes da época (792…931; hoje 1.167). A estratégia de testes documentada contradiz a suíte real (521 testes de API, 378 de domínio, 172 de aplicação, 96 de infra). A parte de comportamento/regra desses docs confere com os testes e tem valor.
- **Impacto:** quem lê esses arquivos como verdade herda premissas erradas.
- **Correção recomendada:** manter em `docs/` só o que descreve comportamento atual; extrair as seções de regra para 3–4 docs por tema (sem SHAs/contagens); mover o resto para `docs/archive/` ou apagar. Ação por arquivo na tabela 10.2.

### LIM-05 — Código morto e nomes enganosos no projeto de testes
- **Severidade:** BAIXO · **Status:** Corrigido no PR #276
- **Onde:** `tests/ControleFinanceiro.Api.Tests/Infrastructure/SqlServerFactAttribute.cs:10`; `CustomWebApplicationFactory.cs:25`; `tests/ControleFinanceiro.Api.Tests/AssemblyInfo.cs:3-5`; `WhatsappUsuarioDomainTests`/`WhatsappConfigAlertaDomainTests` em `Application.Tests`
- **Problema:** `SqlServerFactAttribute` significa "requer PostgreSQL" e o comentário da factory o chama de `PostgresFactAttribute`, que não existe; comentários falam em SQL Server LocalDB; dois testes de domínio estão em `Application.Tests`.
- **Impacto:** confusão para quem mantém a suíte.
- **Correção recomendada:** renomear para `PostgresFactAttribute`, corrigir comentários, mover os dois testes para `Domain.Tests`. Demais itens na tabela 10.1.

### LIM-06 — `.gitignore` inconsistente com o que está versionado
- **Severidade:** BAIXO · **Status:** Corrigido no PR #276 (`appsettings.Development.json` fica versionado — só valores locais — e saiu do ignore; `gitleaks.toml` saiu do ignore; logs duplicados removidos; `contracts/*.tmp` incluído)
- **Onde:** `.gitignore:17`, `:18`, `:22`, `:23-30`
- **Problema:** ignora `src/ControleFinanceiro.Api/appsettings.Development.json`, mas o arquivo está versionado (com `Password=postgres` local); ignora `gitleaks.toml`; lista 8 nomes de log já cobertos por `*.log`; falta `coverage-results/` e `contracts/*.tmp`.
- **Impacto:** o ignore não vale para o arquivo já rastreado.
- **Correção recomendada:** decidir se `appsettings.Development.json` é versionado (tirar do ignore) ou local (`git rm --cached`); limpar duplicatas.

### LIM-07 — `AGENTS.md` genérico e sem os fatos operacionais
- **Severidade:** BAIXO · **Status:** Corrigido no PR #276
- **Onde:** `AGENTS.md:1-29`
- **Problema:** não diz como rodar testes, que o contrato OpenAPI é travado por snapshot (`CF_UPDATE_OPENAPI=1`), que o gate é `coverage-gate.ps1`, que o banco é Postgres, nem as regras de tenant.
- **Impacto:** não orienta quem chega ao repositório.
- **Correção recomendada:** 20 linhas com comandos reais e as 5 armadilhas (filtro de tenant, registrar configuration, snapshot OpenAPI, fuso, migrations aditivas).

### 10.1 Código morto, duplicado ou sem uso

Itens listados nas seções de limpeza dos relatórios, verificados por grep em `src/` e `tests/` salvo indicação. Os relatórios não atribuíram severidade; todos são tratados como **BAIXO** e estão com status **Aberto**, salvo os marcados como **Removido**/**Parcial** na coluna de ação.

| ID | Onde | Situação | Ação recomendada |
|---|---|---|---|
| LIM-C01 | `SharedKernel/Common/Dinheiro.cs` | Usado só em `tests/…/Common/DinheiroTests.cs`; a doc diz "não-negativo" mas `operator -` devolve negativo | Remover com o teste, ou adotar de verdade |
| LIM-C02 | `Domain/Cadastros/Cartoes/NumeroFinalCartao.cs` | Usado só em `NumeroFinalCartaoTests.cs`; `Cartao.NumeroFinal` é `string` com regra diferente | Remover ou adotar |
| LIM-C03 | `SharedKernel/Common/Specification.cs`; `Domain/Financeiro/Specifications/ContaPagarSpecifications.cs` (7 specs) | Usados só em `SpecificationTests.cs` | Remover |
| LIM-C04 | `SharedKernel/Abstractions/ILogHandler.cs` e `LogHandler.cs` | Usados só em testes | Remover |
| LIM-C05 | Classe `AuditTrailEntry` em `SharedKernel/Common/AuditTrailEntry.cs:7-20`; `Serialize`/`Deserialize` (`:30-41`) | A usada é `Infra/Persistence/AuditTrailEntry.cs`; os dois métodos não têm chamadas | Manter só `AuditTrailSerializer.Sanitize` |
| LIM-C06 | `Domain/Financeiro/MovimentacaoFinanceira.cs:101-119` (`CriarCompraCartaoEconomica`), `:163-183` (`AtualizarEconomicaContaPagar`); `App/Financeiro/ContasPagar/ContaPagarSharedHelper.cs:261-266` (`CancelarMovimentacaoEconomicaAsync`) e usos em `ContaPagarRecorrenciaService.cs:95,117,182,276-278,315-317`, `ContaPagarLiquidacaoService.cs:190-192` | Nunca existe linha com `Natureza = Economica`; é código morto com consulta ao banco | Remover (resolve parte de PERF-06). **Parcial no PR #281:** as consultas ao banco foram removidas (PERF-06); os métodos de domínio ficam até a limpeza de código morto |
| LIM-C07 | `Domain/Identidade/ConviteFamilia.cs:93` (`MarcarExpirado`); `StatusConviteFamilia.Expirado` | Sem chamadas; expiração é calculada por data | Remover |
| LIM-C08 | `StatusConciliacao.Cancelada` | Nunca atribuído nem lido | Remover |
| LIM-C09 | `StatusImportacaoWhatsapp.Rejeitado`; `ImportacaoWhatsapp.RejeitadoEmUtc` | Nenhum método os atribui; só aparecem em mapeamentos (`ImportacaoWhatsappQueryService.cs:300, 356, 371`) | Remover ou implementar |
| LIM-C10 | `FechamentoMensal.QuantidadeBloqueiosSnapshot` | Sempre 0 (`Fechar` lança com bloqueios, `:38, 87`) | Remover |
| LIM-C11 | `StatusMovimentacao.PrevistaId`; `NaturezaMovimentacao.Prevista` | Nenhuma fábrica os produz | Remover |
| LIM-C12 | `App/Financeiro/ContasPagar/IContaPagarRepository.cs`; `ContasReceber/IContaReceberRepository.cs` | Usados só no DI (`Infra/DependencyInjection.cs:79-80`), implementações e `tests/…/RepositoryTests.cs` | Remover (com `IRepository<T>`) |
| LIM-C13 | `IPessoaRepository`; `IContaGerencialRepository` (`App/Cadastros`) | Implementados e registrados, usados só em `RepositoryTests.cs` | Remover |
| LIM-C14 | `App/Financeiro/ContasPagar/Queries/ListarContasPagarQuery.cs` e handler | Único uso de MediatR do módulo; só repassa (`ContasPagarController.cs:26`) | Chamada direta |
| LIM-C15 | `App/Dashboard/Queries/GetDashboardResumoQuery*.cs` | Único endpoint do dashboard via MediatR (`DashboardController.cs:42`); em uso, mas inconsistente | Chamada direta |
| LIM-C16 | `ContaPagarAppService` → `ContaPagarCommandService` → serviços (e o par de ContaReceber) | Duas camadas de repasse puro | Remover uma camada |
| LIM-C17 | `App/ImportacoesWhatsapp/ImportacoesWhatsappAppService.cs` + `ImportacaoWhatsappCommandService.cs` | Duas camadas de fachada só com repasse | Remover uma camada |
| LIM-C18 | `App/Financeiro/Recorrencias/RecorrenciaAppService.cs:55-58` | `DefinirFamiliaCorrente` redundante | Remover |
| LIM-C19 | `App/Financeiro/Movimentacoes/MovimentacaoFinanceiraAppService.cs:12-14` | `lookupCache` injetado e não usado | Remover |
| LIM-C20 | `App/Financeiro/Importacao/ImportacaoFaturaService.cs:21` | Parâmetro `familiaId` não usado | Remover |
| LIM-C21 | `App/Financeiro/Importacao/CsvFaturaParser.cs:153-158`, `:55` | `NormalizarDescricao` diz remover "01/03" e apenas trunca; comentário órfão | Corrigir ou remover |
| LIM-C22 | `App/Financeiro/Common/HistoricoMapper.cs:32` | `"PagadorId"` repetido três vezes | Corrigir |
| LIM-C23 | `App/Financeiro/ContasReceber/ContaReceberSharedTypes.cs:20`; `ContasPagar/ContaPagarSharedTypes.cs:24` | `RateioRecorrenciaTemplate` declarado duas vezes | Unificar |
| LIM-C24 | `App/Financeiro/Reembolsos/ReembolsoAppService.cs:176-186` | Regex e `AjustarDescricaoParcela` copiados de `ContaPagar.cs:9-11,445-452` | Reutilizar |
| LIM-C25 | `App/Financeiro/ContasReceber/ContaReceberLiquidacaoService.cs:39-40`; `ContaReceberRecorrenciaService.cs:194-195` | Atribuições sempre sobrescritas; condição redundante | Remover |
| LIM-C26 | `App/Financeiro/Importacao/PdfFaturaParser.cs` | Parser com dependência de PdfPig na Application, usado só por `Infra/ImportacoesWhatsapp/BradescoPdfFaturaReader.cs` | Mover para Infrastructure |
| LIM-C27 | `AgentStreamEventType.Erro` (`App/FinanceAI/AgentStreamEvent.cs`) | Nenhum uso | Remover ou usar |
| LIM-C28 | `LlmRequest.ResponseFormatSchema` (`App/FinanceAI/ILlmClient.cs`) | Só a declaração | Remover |
| LIM-C29 | `IWhatsappOutboundService.EnviarMidiaAsync`; `Infra/FinanceAI/WhatsappOutboundService.cs:31-49` | Sem chamadas em produção; arquivos gerados nunca são enviados como mídia | Remover ou usar |
| LIM-C30 | `FakeLlmClient` e `FakeTranscricaoService` em `Infra/FinanceAI/` | Dublês de teste no assembly de produção, usados como fallback (`ResolvingLlmClient.cs:25,45`; `Infra/DependencyInjection.cs:239`) | `FakeLlmClient` removido no PR #268 (LOG-03); `FakeTranscricaoService` continua |
| LIM-C31 | `App/FinanceAI/Tools/GerenciarCompraPlaneiadaTool.cs` | Erro de digitação no nome do arquivo | Renomear |
| LIM-C32 | `InativiadeConversa` em `App/FinanceAI/WhatsappMensagemService.cs` | Erro de digitação no identificador | Renomear |
| LIM-C33 | Listagens cobertas por `carregar_contexto` | Ver CC-04 | Remover após ajustar o prompt |
| LIM-C34 | `App/ImportacoesWhatsapp/ImportacaoWhatsappSuggestionPayload.cs:113-122` | `GetProjectedExpenseDate` e `GetProjectedInvoiceDueDate` sem uso | Remover |
| LIM-C35 | `App/ImportacoesWhatsapp/ImportacaoWhatsappSharedTypes.cs:22` | `ChavesAfetadas` é preenchido (`AprovacaoService:181, 248, 313, 371, 415`) e nunca lido | Remover |
| LIM-C36 | `App/ImportacoesWhatsapp/ImportacaoWhatsappAprovacaoService.cs:160-171` | `MaterializarComprasCartaoImportadasAsync` é só repasse | Remover |
| LIM-C37 | `App/Conciliacao/ConciliacaoAppService.cs:159-194` | Segundo parser OFX, duplicando `OfxFaturaParser.cs` (e é o que tem o bug) | Unificar (ver LOG-01) — feito no PR #266 |
| LIM-C38 | `App/ImportacoesWhatsapp/ImportacaoWhatsappQueryService.cs:171-176` | Duplica `ImportacaoWhatsappSharedHelper.CarregarImportacaoAsync` e carrega rastreado em leitura | Reutilizar |
| LIM-C39 | `AprovacaoService:351`; `RevisaoService:194-197`; `ProcessamentoService:192,205` | Mensagens com e sem acento misturadas | Padronizar |
| LIM-C40 | `App/Common/Persistence/I*DbContext.cs` (`IReadOnlyCadastrosDbContext`, `IReadOnlyFinanceiroDbContext`, `IReadOnlyImportacoesDbContext`, `IReadOnlyPlanejamentoDbContext`, `IReadOnlyStatusDbContext`) | Zero referências | Remover |
| LIM-C41 | `App/Common/FeatureFlags/FeatureFlags.cs` | Só `AddFeatureFlags` em `Api/Program.cs:63`; nunca consumido | Remover |
| LIM-C42 | `RefreshTokenRequest` e `LogoutRequest` (`Contracts/Auth/AuthContracts.cs:4-5`) | Sem uso; o refresh vem do cookie | Remover |
| LIM-C43 | `IValidationResultFactory`/`ValidationResultFactory` | Duplicata exata de `ValidationExceptionFactory` | Remover |
| LIM-C44 | Pacote `Polly` em `Application.csproj:24` | Só usado em `Infra/FinanceAI/HttpResiliencePolicies.cs` | Remover da Application |
| LIM-C45 | `IAppDbContext.DefinirFamiliaCorrente`; `ICurrentUser.FamiliaId`; `Workspace` e `Familia` duplicados em `UsuarioAutenticadoResponse` | Resíduo da renomeação família→workspace | Unificar quando conveniente |
| LIM-C46 | `Api/Controllers/BootstrapController.cs`; `BootstrapCatalogService`, `IBootstrapCatalogService`, 4 contracts | Scaffold inicial; endpoints anônimos que frontend e bridge não chamam; lista de módulos desatualizada | Remover (conferir o runbook `api-down.md` do repositório de infra, que cita `bootstrap/status`) |
| LIM-C47 | `FamiliaAppService.SeedContasGerenciaisPadraoAsync` / `Api/Controllers/FamiliasController.cs:120-127` versus `ContaGerencialAppService.SeedPlanoInicialAsync` | Dois endpoints para o mesmo seed; o de `familias` não tem referência no frontend nem em testes | Manter um (com checagem de papel, ver SEG-02) |
| LIM-C48 | `AuthAppService.cs`, `FamiliaAppService.cs` (fim de arquivo); `FamiliaAppService.cs:1`, `PessoaResumoFinanceiroService.cs:1` | Linhas em branco soltas; BOM no meio de arquivos | Limpar |
| LIM-C49 | `Api/Controllers/SecurityController.cs` | `security/me` não é usado pelo frontend (só testes) | Remover |
| LIM-C50 | `Api/Controllers/ContasPagarController.cs:29-37` (`GET contas-pagar/cursor`) | Nenhuma referência no frontend nem em testes | Remover |
| LIM-C51 | `Api/Controllers/RecorrenciasController.cs:57-64` (`POST recorrencias/gerar-ocorrencias`) | Sem uso no frontend; o worker já faz a geração | Remover |
| LIM-C52 | `ControleFinanceiro.Api.csproj:15` | Pacote `AspNetCore.HealthChecks.UI.Client` sem uso | Remover |
| LIM-C53 | `Api/Configuration/ObservabilityExtensions.cs:26,92-95` | `GetActivitySource()` e `StartActivity()` sem chamadores | Remover |
| LIM-C54 | `Api/Configuration/RateLimitPolicies.cs:46` | `DefaultPolicy` usada só em teste | Remover ou usar como limitador global (SEG-29) |
| LIM-C55 | `Api/Configuration/AuthOptions.cs:8,11,18-20`; `AuthenticationServiceCollectionExtensions.cs:128-136` | Modo `JwtBearer` sem configuração em nenhum appsettings; é o default da classe e não funciona sem `Authority` | Remover e deixar `SelfJwt` como default |
| LIM-C56 | `Api/Program.cs:28-31` | `AddCommandLine(args)` redundante | Remover |
| LIM-C57 | `src/ControleFinanceiro.Api/App_Data/importacoes-whatsapp/` | 6 arquivos locais não versionados (faturas de teste) na árvore do projeto | Apagar da máquina |
| LIM-C58 | `Infra/Events/Handlers/ContaPagarCriadaEventHandler.cs`, `ContaPagarLiquidadaEventHandler.cs`, `ContaReceberRecebidaEventHandler.cs` | Só logam | Decisão de arquitetura (ver ARQ-15) |
| LIM-C59 | As 6 `*Configuration` órfãs | Hoje são código morto | **Aplicadas** no PR #268 (INT-21) |
| LIM-C60 | `Infra/Migrations/20260914191448_AddConciliacaoConcurrency.cs` | `Up` sem operações; inofensiva | Nenhuma ação necessária |
| LIM-C61 | `Infra/ImportacoesWhatsapp/PdfTextTokenizer.cs` (377 linhas) | Parser manual redundante com o PdfPig | Remover se os testes de fatura passarem só com PdfPig (ver LOG-22) |
| LIM-C62 | Arquivo de teste de extração por visão em `tests/ControleFinanceiro.Application.Tests/FinanceAI/` (`…VisionExtracaoServiceTests.cs`) | Só 2 linhas de comentário ("foi movido") | **Removido** (branch `claude/limpeza-backend`) |
| LIM-C63 | `tests/ControleFinanceiro.Application.Tests/Builders/ContaPagarBuilder.cs` (256 linhas) | Nenhuma referência | **Removido** (branch `claude/limpeza-backend`) |
| LIM-C64 | `tests/ControleFinanceiro.Domain.Tests/Builders/PessoaBuilder.cs` (81) e `ContaGerencialBuilder.cs` (85) | Nenhuma referência | **Removido** (branch `claude/limpeza-backend`) |
| LIM-C65 | `tests/ControleFinanceiro.Domain.Tests/Abstractions/InMemoryLogHandler.cs` (75) | Nenhuma referência | **Removido** (branch `claude/limpeza-backend`) — `ILogHandler`/`LogHandler` (LIM-C04) continuam |
| LIM-C66 | `tests/ControleFinanceiro.Domain.Tests/Builders/ContaPagarBuilder.cs` (225) | Usado só em `SpecificationTests.cs:15,139` | Manter ou enxugar (sai com LIM-C03) |
| LIM-C67 | `CustomWebApplicationFactory.EnsureCreatedWithRetryAsync` (`:182-193`); `DbGate` | Não chamado; redundante com paralelismo desligado | **Corrigido** (branch `claude/limpeza-backend` e PR #282): `EnsureCreatedWithRetryAsync` removido na limpeza; `DbGate` removido no TST-04 |

### 10.2 Documentação e comentários desatualizados

Todos tratados como **BAIXO**, status **Aberto**. Documentos do repositório de infra (`controle-financeiro-infra/docs`) estão fora deste repositório e aparecem aqui só porque os relatórios os citaram.

| ID | Onde | Divergência | Ação recomendada |
|---|---|---|---|
| LIM-D01 | `SharedKernel/Common/Dinheiro.cs:5-8` | Comentário promete valor "não-negativo"; `operator -` e `DePermitindoNegativo` devolvem negativos | Corrigir ou remover (LIM-C01) |
| LIM-D02 | `Domain/Financeiro/FaturaCartaoCompetencia.cs:17-19` | Comentário da regra de fechamento não vale para dia 29–31 em meses curtos | Corrigir com INT-23 |
| LIM-D03 | `Domain/Events/IDomainEvent.cs:5` | "mantém compatibilidade com usages existentes" — é só um alias vazio | Remover (ARQ-14) |
| LIM-D04 | `App/Financeiro/Status/AtualizacaoStatusContasService.cs:8-13` | Diz que sem tenant o filtro global fica desativado; o filtro retorna vazio (`AppDbContext.cs:285`) e o job roda por workspace | Corrigir comentário |
| LIM-D05 | `Api/BackgroundServices/RecorrenciaMensalWorker.cs:15-17`; `docs/07_REGRAS_DE_NEGOCIO_DETALHADAS.md` (§ "Ciclo mensal de recorrência", linha 226 em diante) | Descrevem a geração como idempotente; só vale para cartão (INT-03). O arquivo `docs/07_…` não existe em `docs/` deste repositório | Corrigir após INT-03 |
| LIM-D06 | `docs/06_MODELO_DE_DOMINIO_E_DADOS.md:272` | Lista a natureza `Economica`; o código nunca cria. O arquivo não existe em `docs/` deste repositório | Corrigir onde o documento estiver |
| LIM-D07 | `docs/AGENTE_IA_E_MCP.md:20-22` | "Regras de negócio não são duplicadas" — vale só para as 4 operações guiadas | Corrigir (ARQ-01) |
| LIM-D08 | `docs/AGENTE_IA_E_MCP.md:39-42` | "nada é gravado sem confirmação" — vale só para as guiadas; o código de confirmação pode ser reutilizado pelo modelo | **Corrigido** no PR #276 |
| LIM-D09 | `docs/AGENTE_IA_E_MCP.md:59`; `controle-financeiro-infra/docs/14_ROADMAP_MVP_E_FUTURO.md:44` | "Visualizadores não executam operações de escrita" / controle de acesso por papel como entregue — falso para 8 ferramentas e para toda a API REST | **Corrigido** no PR #276 |
| LIM-D10 | `docs/AGENTE_IA_E_MCP.md:51-54` | "só cadastra com cadastrarRecebedor=true" — `PlanejadorLancamento` propõe cadastro novo sem a flag quando não há parecido | Corrigir |
| LIM-D11 | `docs/AGENTE_IA_E_MCP.md:74` | "rate limit padrão da API" — omite que lotes não têm limite de itens | **Corrigido** no PR #276 |
| LIM-D12 | `docs/AGENTE_IA_E_MCP.md:75-77` | Não menciona que as anotações são inferidas por prefixo de nome e erram | Corrigir (CC-04) |
| LIM-D13 | `docs/AGENTE_IA_E_MCP.md` | Sem seção sobre provedores, configuração por família, limitação do Data Protection, rota de arquivos gerados, canal WhatsApp e alertas | Acrescentar |
| LIM-D14 | `App/FinanceAI/FinanceAgentSystemPrompt.cs:17` | "Membro consulta os próprios dados; Administrador, os de todos" — regra não implementada | Corrigir ou implementar (SEG-13) |
| LIM-D15 | `App/Conciliacao/ConciliacaoFaturaAppService.cs:33` | Limite de 128 MB contrasta com 5 MB (extrato) e 10 MB (anexos e webhook) | Alinhar e documentar (SEG-20) |
| LIM-D16 | Conciliação bancária (mensagem de erro e docs) | Formato de CSV aceito (`data;descricao;valor;documento`, com cabeçalho) não está descrito | Documentar (LOG-09) |
| LIM-D17 | `controle-financeiro-infra/docs/evaluation/RELATORIO_DESENVOLVIMENTO_2026-07-04.md:159` | Descreve o esquecimento como implementado; falha no segundo uso e é incompleto | Corrigir (SEG-09, LOG-04) |
| LIM-D18 | `controle-financeiro-infra/docs/34_SEGURANCA_COMPLETA.md:88`, `:235` | Diz que o refresh token é persistido no estado do frontend (é cookie HttpOnly); cita `AuthAppService.cs:70` para a rotação (hoje linhas 78-79) | Corrigir |
| LIM-D19 | `App/Privacidade/PrivacidadeAppService.cs:8-10` e XML-doc do controller | Justificam manter dados financeiros por "obrigação legal de guarda", sem base para finanças pessoais | **Corrigido** no PR #268 (SEG-09) |
| LIM-D20 | `Api/BackgroundServices/AtualizacaoStatusContasWorker.cs:7`; `TransicaoStatusFuturoWorker.cs:7` | Comentário diz "a cada 12h"; o código usa 4h (linhas 15 e 13) | Corrigir |
| LIM-D21 | `Api/Program.cs:145`, `:155` | Descrição do Swagger "Bootstrap inicial…"; descrição do Bearer cita modo que produção não usa | Corrigir |
| LIM-D22 | `Api/Program.cs:246` | Comentário diz que a CSP permite comunicação com o provedor de LLM; a política (linhas 230-236) não tem essa origem | Corrigir |
| LIM-D23 | `Api/Filters/RequireFamiliaIdAttribute.cs:10` | Transição familia→workspace pela metade (claims duplicadas em `ApiKeyAuthenticationHandler.cs:111-112`; o handler Development só emite `familiaId`) | Concluir a transição (LIM-C45) |
| LIM-D24 | `Api/Configuration/RateLimitPolicies.cs:11` | "30 mensagens por minuto" correto, mas `PerfilWhatsappController`/`WhatsappController` não usam a política | **Corrigido** no PR #276 (limitador global) |
| LIM-D25 | `Api/Controllers/WhatsappController.cs:14` | "não expor publicamente" — a rota está no host público; a proteção é só a API key interna | Corrigir |
| LIM-D26 | `controle-financeiro-infra/docs/RUNBOOKS/api-down.md` | Cita `bootstrap/status`; o healthcheck real é `/health/live` (`railway.toml:5`) | Corrigir |
| LIM-D27 | `Infra/Persistence/AppDbContext.cs:244-250` | Diz que a concorrência otimista é pelo `ConcurrencyStamp`; `ContaPagar` e `FaturaCartao` também usam `UpdatedAtUtc` | Corrigir com CC-11 |
| LIM-D28 | `Infra/Alertas/WebPushService.cs:38`, `:89,109` | Comentários afirmam RFC 8291 e `aes128gcm`; o código implementa (incompleto) o esquema antigo | **Corrigido** no PR #268 (LOG-06: serviço reescrito com biblioteca) |
| LIM-D29 | `Infra/Migrations/20261109120000…:13-14` | Comentário diz "smallest Id"; a ordenação é por `CreatedAtUtc`, depois `Id` | Corrigir |
| LIM-D30 | `docs/00_BOOTSTRAP_BACKEND.md` | Checklist inicial; cita SQL Server | **Corrigido** no PR #276 |
| LIM-D31 | `docs/99_PROGRESS_TEMPLATE.md` | Template vazio | **Corrigido** no PR #276 |
| LIM-D32 | `docs/02_MVP_FECHAMENTO.md` | Fechamento de MVP; Sonar e `-m:1` | **Corrigido** no PR #276 |
| LIM-D33 | `docs/00_PROGRESS.md` | Log de 191 linhas com stack antiga e "não publicado" | **Corrigido** no PR #276 |
| LIM-D34 | `docs/IMPLEMENTATION_PLAN_2026_09.md` | Tabela de estados defasada | **Corrigido** no PR #276 |
| LIM-D35 | `docs/PLATFORM_IMPLEMENTATION.md` | Migração .NET 10 concluída; versões defasadas | **Corrigido** no PR #276 |
| LIM-D36 | `docs/SECURITY_IMPLEMENTATION.md` | Conteúdo técnico válido; seção "Validação" é histórico | **Corrigido** no PR #276 |
| LIM-D37 | `docs/FINANCIAL_IMPLEMENTATION.md` | Regra do resumo válida; validação é histórico | **Corrigido** no PR #276 |
| LIM-D38 | `docs/NEG07_CASH_HEALTH.md`; `docs/NEG08_ANOMALIES.md` | Regras válidas; SHAs, contagens e "pendente" defasados | **Corrigido** no PR #276 |
| LIM-D39 | `docs/RECORRENCIA_CICLO_20260912.md` | Regra válida; "não houve deploy" defasado | **Corrigido** no PR #276 |
| LIM-D40 | `docs/CONCILIACAO_FATURA_20260915.md`; `docs/FATURAS_MULTIBANCO_20260925.md`; `docs/BRADESCO_OCR_IMAGEM_20260925.md` | Comportamento e limites válidos; histórico de publicação defasado; os três se sobrepõem | **Corrigido** no PR #276 |
| LIM-D41 | `docs/01_ESTRATEGIA_DE_TESTES_BACKEND.md` | Contradiz a suíte real | **Corrigido** no PR #276 |
| LIM-D42 | `docs/AGENTE_IA_E_MCP.md` | Avaliado como atual pela área de testes (que conferiu só os pontos cobertos por testes); a área do agente aponta as divergências LIM-D07 a LIM-D13 | Parcial no PR #276 (D08, D09 e D11 corrigidos; seções de confirmação, papel, seleção de ferramentas e limites do MCP atualizadas) |
| LIM-D43 | Comentários em `tests/…/AssemblyInfo.cs:3-5`, `SqlServerFactAttribute.cs`, `CustomWebApplicationFactory.cs:25`, `Directory.Build.props:24`, `scripts/coverage-gate.ps1:8` | Resquícios de SQL Server e de quando o repositório tinha pasta `backend/` | **Corrigido** no PR #276 |

---

## 11. Melhorias de produto/fluxo

### PRD-01 — Lista de itens da fatura não soma o total da fatura
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #281 (item cancelado aparece como a compra, com o próprio status, mais a linha "Estorno: ..." negativa com `ehEstorno = true`; a soma das linhas bate com o total. `totalItems` passa a contar as duas linhas)
- **Onde:** `App/Financeiro/Faturas/FaturaCartaoAppService.cs:751-777` versus `:548,574`
- **Problema:** item cancelado é exibido apenas como linha "Estorno" com valor negativo, mas o total da fatura já exclui cancelados.
- **Impacto:** fatura com compras de 100 e 50, a de 50 cancelada: total = 100; itens listados = 100 e −50 (soma 50).
- **Correção recomendada:** omitir cancelados da lista, exibir o par compra + estorno, ou marcar o cancelado fora da soma (alinhar com o frontend).

### PRD-02 — Reembolso não pode ser refeito
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #281 (`POST /api/v1/reembolsos/{grupoReembolsoId}/cancelar` cancela as contas a receber abertas e libera as contas a pagar; recusa com 400 se alguma já foi recebida. Recriar com o grupo sem conta a receber ativa libera as contas; o parcelado só usa as parcelas a partir da atual que não estão canceladas)
- **Onde:** `App/Financeiro/Reembolsos/ReembolsoAppService.cs:55-56,146-147`, `:61-64`
- **Problema:** a mensagem manda "cancelar o reembolso existente", mas nenhum código limpa `GrupoReembolsoId` da ContaPagar. Cancelar as contas a receber não libera a origem. Com `ParcelarIgual` a partir da parcela 5/10, o reembolso é espalhado por todas as 10 parcelas, inclusive pagas e canceladas.
- **Impacto:** reembolso criado com valor errado fica definitivo, salvo `RemoverDaFatura`, que apaga tudo.
- **Correção recomendada:** operação "cancelar reembolso" que cancela as ContasReceber abertas do grupo e limpa o grupo nas ContasPagar; ou permitir novo reembolso quando todas as CR do grupo estão canceladas.

### PRD-03 — Sugestão por histórico usa só a primeira palavra da descrição
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #281 (as duas palavras mais específicas, sem as genéricas — "compra", "pagamento", "pix"... — e sem acento; pré-filtro no banco e comparação por início de palavra; sugestão por descrição exige maioria dos lançamentos)
- **Onde:** `App/FinanceAI/Agente/Operacoes/SugestaoLancamentoService.cs:47,78,117-123`
- **Problema:** o termo de busca é a primeira palavra com 3+ letras, comparada por LIKE com `Descricao.ToLower()` (sem remover acento do lado do banco).
- **Impacto:** "Conta de luz" busca por "conta" e casa com "Conta de água"; o resumo mostra fornecedor/categoria errados como "sugerido pelo histórico". "agua" não encontra "Água".
- **Correção recomendada:** ignorar palavras genéricas, usar as duas mais específicas, comparar com `unaccent`/coluna normalizada e só sugerir acima de um limiar.

### PRD-04 — Ferramenta `gerenciar_pessoa` cria todo mundo como "membro da família"
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #281 (sem tipo informado, `gerenciar_pessoa` cria recebedor, não pagador; descrição do schema atualizada)
- **Onde:** `App/FinanceAI/Tools/GerenciarPessoaTool.cs:73-74`; definição de membro em `App/FinanceAI/Agente/CarregarContextoTool.cs:46`, `ResumoCadastroPrompt.cs:39`, `Operacoes/PlanejadorLancamento.cs:121`
- **Problema:** `ehPagador` e `ehRecebedor` têm padrão `true`; "membro" é definido como `EhPagador && EhRecebedor`.
- **Impacto:** "cadastra a Padaria do Zé" cria uma pessoa que aparece na lista de membros e vira candidata a pagador.
- **Correção recomendada:** padrão `ehRecebedor=true`, `ehPagador=false`, ou exigir o tipo no schema.

### PRD-05 — Ferramenta `buscar_saldo_atual` anuncia filtro `contaBancariaId` que não existe
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #277 (`buscar_saldo_atual` lê `contaBancariaId` e o executor resolve nomes); teste de filtro por nome no PR #281
- **Onde:** `App/FinanceAI/Tools/BuscarSaldoAtualTool.cs:34-45`
- **Problema:** schema e descrição oferecem o filtro; o código nunca lê o `inputJson` e devolve todas as contas.
- **Impacto:** "qual o saldo da conta X?" devolve todas as contas; o modelo pode somar tudo; tokens desnecessários.
- **Correção recomendada:** implementar o filtro (aceitando nome) ou remover do schema.

### PRD-06 — Totais da listagem de contas
- **Severidade:** BAIXO · **Status:** Corrigido no PR #281 (Pendente/Vencido/Vence hoje somam o saldo em aberto das parciais; em contas a pagar a exceção de cartão só vale para `EM_FATURA`, então compras liquidadas não somam com a fatura; ordenação desempata por `Id`, inclusive a por nome de coluna)
- **Onde:** `App/Financeiro/ContasPagar/ContaPagarQueryService.cs:41,211-220`; `App/Financeiro/ContasReceber/ContaReceberQueryService.cs:169-175`
- **Problema:** "Pendente/Vencido" soma o valor cheio de contas `PARCIAL`, não o saldo. Em ContaPagar, pedir `EM_FATURA` remove o filtro de cartão do resumo inteiro, e "Liquidado" soma compras de cartão e também a conta da fatura. Ordenação sem desempate por `Id` pode repetir ou pular itens entre páginas.
- **Impacto:** totais do topo da listagem não batem com o que o usuário deve.
- **Correção recomendada:** subtrair pagamentos parciais; aplicar a exceção de cartão só ao status `EM_FATURA`; `ThenBy(Id)`.

### PRD-07 — Resumo do dashboard: totais a pagar/receber ignoram o filtro de contas bancárias e incluem todo o atraso
- **Severidade:** BAIXO · **Status:** Corrigido no PR #281 (com `contaBancariaIds`, os totais somam as contas daquelas contas bancárias e as que não têm conta definida; o atraso continua incluído de propósito, porque também sai do saldo projetado)
- **Onde:** `App/Dashboard/DashboardResumoService.cs:36-38, 44, 52-65`
- **Problema:** `saldoAtual` respeita `ContaBancariaIds`, mas `totalAPagar`/`totalAReceber` não; os totais somam tudo com vencimento ≤ data final, sem limite inferior.
- **Impacto:** filtrando uma conta, o "saldo projetado" subtrai as contas a pagar de todas as contas.
- **Correção recomendada:** aplicar o filtro quando a conta tiver `ContaBancariaId`, ou sinalizar que os totais são globais.

### PRD-08 — Heurística de categoria casa por substring curta
- **Severidade:** BAIXO · **Status:** Corrigido no PR #281 (marcadores casam por palavra inteira; prefixo só onde marcado, como `SUPERMERC*`; na conta gerencial casam no início de palavra, então "POSTO" não casa "Impostos")
- **Onde:** `App/ImportacoesWhatsapp/HeuristicMatchingService.cs:50-55, 64, 72`
- **Problema:** marcadores como `"ALE"`, `"99"`, `"POSTO"` são testados com `Contains`.
- **Impacto:** "GALERIA", "VALE REFEICAO", "ALEXANDRE" → Combustível; qualquer descrição com "99" → Transporte; "POSTO" casa com a conta gerencial "Impostos". É sugestão (confiança 0,67), mas vem pré-preenchida.
- **Correção recomendada:** casar por token inteiro.

### PRD-09 — `criar_lancamento` ajusta a data de emissão futura sem avisar
- **Severidade:** BAIXO · **Status:** Corrigido no PR #281 (aviso no resumo: "A data dd/MM/aaaa é futura: o lançamento fica com emissão hoje (...) e vencimento em dd/MM")
- **Onde:** `App/FinanceAI/Agente/Operacoes/CriarDespesaOperacao.cs:163`
- **Problema:** `emissao = data <= hoje ? data : hoje`, enquanto o resumo mostra a data informada.
- **Impacto:** o usuário confirma o resumo com a data de amanhã e o registro fica com emissão de hoje.
- **Correção recomendada:** mostrar no resumo "emissão hoje, vencimento em dd/MM" quando houver ajuste.

### 11.1 Dependências do frontend (itens parciais do PR #521 do frontend)

### UX-W-22 — Conciliação bancária: sugestão sem dados da movimentação e sem "criar lançamento" a partir do item
- **Severidade:** MÉDIO · **Status:** Corrigido no PR #284 (`ItemConciliacaoResponse` ganhou `sugestaoMovimentacao` e `movimentacaoVinculada` (id, data, valor, tipo, descrição, status), carregados numa consulta só para todos os itens; `POST /api/v1/conciliacoes/{conciliacaoId}/itens/{itemId}/criar-lancamento` cria, numa transação, a conta a pagar (débito) ou a receber (crédito) liquidada na conta bancária do extrato, na data e no valor do item, e concilia o item com a movimentação gerada. 404 para conciliação de outra família ou item inexistente; 400 para item já conciliado/ignorado, rateio que não fecha o valor, pessoa/forma/conta gerencial inválida)
- **Onde:** `App/Conciliacao/ConciliacaoAppService.cs`, `App/Conciliacao/LancamentoItemExtratoAppService.cs`, `Api/Controllers/ConciliacoesController.cs`
- **Problema:** a sugestão devolvia só `sugestaoMovimentacaoId` e `scoreSugestao`; a tela precisava de outra chamada por item para mostrar o par, e um item sem lançamento exigia criar a conta em outra tela e voltar para vincular.
- **Correção aplicada:** ver status. A criação reaproveita `IContaPagarCriacaoService`/`IContaReceberCriacaoService` e os validators das contas, então valem as mesmas regras das telas.

### UX-W-23 — Importação do WhatsApp: sem download do documento original
- **Severidade:** BAIXO · **Status:** Corrigido no PR #284 (`GET /api/v1/importacoes-whatsapp/{id}/documento`, autenticado, lê pelo `IFileStorage` do PR #280 com o filtro de família; sempre `Content-Disposition: attachment` com nome sem diretórios, aspas ou caracteres de controle (até 150 caracteres); `Content-Type` só de uma lista de tipos conhecidos (PDF, imagens, texto/CSV, planilhas, OFX), senão `application/octet-stream`; `nosniff` já vem do pipeline. 404 com mensagem quando a importação veio só como texto ou o arquivo foi removido pela retenção de 90 dias (SEG-38); 404 simples para importação inexistente ou de outra família)
- **Onde:** `App/ImportacoesWhatsapp/ImportacaoWhatsappDocumentoQueryService.cs`, `Api/Controllers/ImportacoesWhatsappController.cs`

### UX-W-29 — Convites: "copiar link" de convite pendente
- **Severidade:** BAIXO · **Status:** Corrigido no PR #284 (o token é guardado só como hash, então a listagem continua sem token; `POST /api/v1/familias/convites/{id}/regenerar-link`, só para administrador da família, gera token novo para convite pendente ou expirado, invalida o anterior, renova a validade e devolve o token apenas nessa resposta (`ConviteCriadoResponse`, o mesmo da criação). Convite aceito ou revogado → 400; de outra família → 404. A troca entra na trilha de auditoria como `Updated` de `ConviteFamilia`, com o hash mascarado)
- **Onde:** `Domain/Identidade/ConviteFamilia.cs` (`RegenerarToken`), `App/Identidade/FamiliaAppService.cs`, `Api/Controllers/FamiliasController.cs`

---

## 12. Verificado e OK

O que os relatórios confirmaram estar correto, por leitura de código.

**Isolamento de tenant**
- Filtro global de tenant aplicado por convenção a todas as 32 entidades `TenantEntity` (`AppDbContext.cs:285`); nenhuma ficou sem filtro.
- Jobs rodam por workspace (`WorkspaceJobRunner`).
- Os `IgnoreQueryFilters` fora do agente são pontuais e justificados (lookup de telefone no webhook e seed por família com `WHERE FamiliaId`).
- Nas áreas de importação, conciliação, dashboard, planejamento e anexos não foi achada consulta que contorne os filtros, exceto a resolução de família do webhook, que é intencional.
- Os CRUDs de cadastro são sempre filtrados por tenant via query filter.

**Persistência e concorrência**
- Dinheiro em `numeric(18,2)`; FKs `Restrict` nas entidades financeiras.
- Concorrência otimista em ContaPagar, ContaReceber, FaturaCartao e MovimentacaoFinanceira (protege pagar/fechar fatura e liquidar em duplicidade).
- `AtomicOperation` serializável com execution strategy.

**Autenticação e sessão**
- Todo controller de negócio tem `[Authorize]` de classe.
- Modo `Development`/`X-Debug-User` é barrado no startup fora de Development/Testing.
- Chave JWT validada (presença e tamanho).
- Refresh token opaco de 64 bytes com hash SHA-256, rotação com token de concorrência, em cookie HttpOnly.
- API keys guardadas como hash/prefixo, com validade padrão, e não podem gerenciar outras chaves.
- Convites com token hasheado e proteção de "último administrador" em remover/alterar papel.
- Os dois webhooks usam comparação em tempo constante; a API key interna da bridge é obrigatória (503 se não configurada).
- O erro 500 não vaza detalhes.
- Não foram encontrados segredos reais em `appsettings*.json`.
- Endpoints anônimos esperados e adequados: `auth/google`, `auth/refresh`, `auth/logout`, `familias/convites/{token}`, `/health*`; `/swagger` só em Development/Testing.

**Domínio**
- Domínio não anêmico: agregados com construtor privado, fábricas estáticas, setters privados.
- Arredondamento monetário quase sempre explícito (2 casas, AwayFromZero).
- Carnaval tratado como dia não útil (correto para banco).
- Não há divergência entre o domínio e a documentação externa sobre Value Objects, Specification, `Dinheiro` e eventos de domínio (não são mencionados).

**Importação, conciliação e anexos**
- Conciliação de fatura por PDF: transação (`IAtomicOperation`), hash de arquivo com índice único, checagem otimista de valor, validação dos IDs devolvidos pelo LLM, arquivo temporário com `DeleteOnClose`.
- Upload de anexos: whitelist de MIME/extensão, limite de tamanho, contenção de path no storage; download como attachment e autenticado.
- Processos Python via `ArgumentList` (sem shell), senha por stdin, diretório temporário apagado em `finally`.
- Limite de upload de PDF checado em streaming.

**Agente de IA**
- O pipeline novo (`ExecutorFerramentas` + `OperacaoTool` + `ResolvedorArgumentos`) resolve nome para ID, devolve erro estruturado, delega aos serviços das telas e exige confirmação em duas etapas — nas 4 operações que cobre.
- Não há ferramenta órfã: todas as classes `*Tool` de `App/FinanceAI/Tools/` estão registradas em `Infra/DependencyInjection.cs`.

**Testes e pipeline**
- `OpenApiContractTests` trava o contrato publicado e o CI publica o artifact.
- Testes de concorrência reais (`AppDbContextConcurrencyTests`, `AuthRefreshConcurrencyTests`, `TenantAndRefreshSecurityTests`).
- Ciclo de fatura/recorrência/conciliação com asserts de valor e idempotência (`DashboardFinancialIntegrityTests`, `RecorrenciaCartaoCicloTests`, `ConciliacaoFaturaTests`, `ReembolsosControllerTests`).
- Cobertura do domínio em 92,7%.
- Fixtures sintéticas para OCR/PDF protegido (sem dados pessoais versionados); skips condicionais justificados.
- `coverage-gate.ps1` com merge via ReportGenerator e dump de TRX em falha.
- Dockerfile multi-stage com camada de restore separada e `pypdf` pinado; healthcheck `/health/live`.
- A parte de comportamento/regra dos docs de conciliação, faturas multibanco, OCR, recorrência, NEG-07 e NEG-08 confere com os testes.

---

## 13. Plano de correção em ondas

Cada correção deve vir com o teste de regressão do caso descrito no item. Itens sem verificação em produção (INT-01, ARQ-02, SEG-26) começam por uma checagem, não por código.

### Onda 1 — Segurança e integridade de dados

**1.1 Parar perda e duplicação de dados**
- Investigar e neutralizar as migrations de dedup: INT-01, INT-46.
- Valores errados na entrada: INT-02, INT-42.
- Duplicação por recorrência: INT-03, INT-09, INT-10.
- Duplicação por importação e criação: INT-07, INT-08, INT-12, INT-13, INT-14, INT-27, INT-34.
- Duplicação pelo agente/WhatsApp: INT-40, INT-41 (com LOG-28).
- Schema: INT-20, INT-21, SEG-30.
- Operação que apaga estado a cada deploy: ARQ-02, LOG-03, ARQ-08.

**1.2 Autorização e isolamento**
- SEG-01 (já corrigido no PR #245), SEG-02 (com CC-09), SEG-03, SEG-04, SEG-13, SEG-14, SEG-21, SEG-22, SEG-23, SEG-26, SEG-27, LOG-18.

**1.3 Privacidade, sessão e dados sensíveis**
- SEG-09, LOG-04, SEG-11, SEG-25, LOG-32.

**1.4 Agente de IA**
- SEG-06, SEG-12, SEG-07, SEG-08, SEG-15, SEG-16.

**1.5 Borda da API e validação de entrada**
- SEG-05, SEG-29, SEG-28, SEG-10, SEG-24, SEG-17, SEG-18, SEG-19, SEG-20, SEG-31, SEG-32.
- Baixos de segurança, junto com os arquivos tocados: SEG-33, SEG-34, SEG-35, SEG-36, SEG-37, SEG-38.

### Onda 2 — Regras financeiras

- Data de negócio única (pré-requisito para testar o resto): INT-22, LOG-23.
- Parcelamento e arredondamento: INT-04, INT-26, INT-45.
- Competência e fatura de cartão: INT-05, INT-23, INT-06, INT-31, INT-15, INT-28, INT-16, PRD-01, ARQ-11, ARQ-12.
- Liquidação, status e rateios: INT-11, INT-32, INT-33, INT-30, LOG-24, ARQ-03.
- Fechamento, planos e reembolso: INT-29, INT-24, PRD-02.
- Calendário: INT-25 (somente depois de INT-03).
- Importação WhatsApp e conciliação: INT-35, INT-36, INT-37, INT-38, LOG-01, LOG-02, LOG-08, LOG-09, LOG-10, ARQ-04.
- Cadastros com efeito financeiro: INT-43, INT-44, ARQ-05.
- Agente gravando pelas regras das telas: ARQ-01 (começando por INT-17, INT-18, INT-19), INT-39, LOG-12.
- Números que o agente e as telas mostram: LOG-13, LOG-14, LOG-15, LOG-16, LOG-17, PRD-06, PRD-07.

### Onda 3 — Limpeza, otimização e arquitetura

- Tratamento de erros e robustez: LOG-05, LOG-20, LOG-34, LOG-11, LOG-19, LOG-21, LOG-22, LOG-25, LOG-26, LOG-27, LOG-29, LOG-30, LOG-31, LOG-33.
- Componentes inoperantes: LOG-06, LOG-07.
- Arquitetura: ARQ-06, ARQ-07, ARQ-09, ARQ-10, ARQ-13, ARQ-14, ARQ-15, ARQ-16, ARQ-17, ARQ-18.
- Clean code: CC-01, CC-02, CC-03, CC-04, CC-05, CC-06, CC-07, CC-08, CC-10, CC-11.
- Performance: PERF-01, PERF-02, PERF-03, PERF-04, PERF-05, PERF-06, PERF-07, PERF-08, PERF-09, PERF-10, PERF-11.
- Limpeza de arquivos e docs: LIM-01, LIM-02, LIM-03, LIM-04, LIM-05, LIM-06, LIM-07, mais as tabelas 10.1 (LIM-C01 a LIM-C67) e 10.2 (LIM-D01 a LIM-D43).
- Melhorias de fluxo: PRD-03, PRD-04, PRD-05, PRD-08, PRD-09.

### Onda 4 — Testes

- Proteção contra vazamento entre famílias: TST-01.
- Gate honesto: TST-02, TST-11.
- Migrations exercitadas: TST-03.
- Suíte rápida e confiável: TST-04, TST-09, TST-08.
- Qualidade dos asserts e lacunas: TST-05, TST-06.
- Pipeline e ferramentas: TST-07, TST-10, TST-12.

## 14. Rodada 2 — Backend

Segunda rodada de revisão (achados `R2-BE-01` a `R2-BE-48`). Status possíveis: **Corrigido**, **Corrigido em parte** (o que ficou de
fora está descrito), **Documentado** (comportamento mantido, com o motivo) e **Pendente** (depende de
migration, de decisão de produto ou de área em alteração por outro trabalho — com a mudança necessária).
Nenhuma correção desta rodada altera o modelo EF nem cria migration.

### 14.1 Cartão, fatura e recorrência

| ID | Status | O que foi feito / o que falta |
|---|---|---|
| R2-BE-01 | Corrigido | Liquidar direto uma compra de cartão devolve 400; só a conta consolidada da fatura paga a fatura (`ContaPagarLiquidacaoService`). |
| R2-BE-02 | Corrigido | Edição que retira o cartão limpa `FaturaCartaoId`; troca de cartão ou de vencimento reatribui a fatura (`ReatribuirFaturasCartaoAsync`). |
| R2-BE-03 | Corrigido | A fatura de destino também é conferida depois de aplicar a edição; fechada ou paga recusa (400). |
| R2-BE-04 | Corrigido | `AlterarFuturasAsync` valida uma vez, aplica as guardas de fatura (origem e destino) em lote e recusa a conta consolidada. O item (d), dado como incerto, foi confirmado por teste: os vencimentos das ocorrências de cartão iam para o mês errado; agora vencimento e competência são preservados e a data da compra acompanha o mês. |
| R2-BE-05 | Corrigido | Baixa parcial com "atualizar recorrência" não reescreve o modelo nem as futuras (contas a pagar e a receber). |
| R2-BE-06 | Corrigido | Remover da fatura recusa quando há reembolso recebido (total ou parcial) e só apaga os reembolsos das parcelas removidas. |
| R2-BE-07 | Corrigido | Reembolso usa a mesma regra de descrição de parcela do domínio (`ContaReceber.AjustarDescricaoParcela`); a regex duplicada saiu. |
| R2-BE-15 | Corrigido em parte | `AtualizarValorFuturasAsync` e "alterar futuras" pulam ocorrências com baixa parcial. Ficou como dívida: o sincronizador ainda carrega todas as faturas dos cartões afetados a cada gravação e os rateios das futuras são lidos por ocorrência (filtrar por competência afetada e carregar em lote). |
| R2-BE-17 | Corrigido | Removido o `Update` em entidade já rastreada. |
| R2-BE-22 | Documentado | Parcelas liquidadas na criação geram movimentações efetivadas com a data de cada parcela. Mantido: é a regra atual de compra parcelada já quitada; mudar para liquidar só a parcela 1 é decisão de produto. Com o R2-BE-23, essas movimentações futuras deixam de compor o saldo atual antes da data. |
| R2-BE-31 | Corrigido | Ver 14.4. |
| R2-BE-33 | Corrigido em parte | Regra encerrada não é reescrita pela edição pontual; "alterar futuras" de contas a receber roda em transação e pula parciais; a baixa automática na edição ignora movimentações canceladas. Mantido: a edição pontual que envia `Recorrencia` continua atualizando a regra (o frontend depende disso para editar a configuração); separar em uma operação explícita "alterar série" exige mudança de contrato com o frontend. |

### 14.2 Validação, erros e regras financeiras

| ID | Status | O que foi feito / o que falta |
|---|---|---|
| R2-BE-08 | Corrigido em parte | O plano só aceita, para a conta das parcelas, recebedor marcado como recebedor, forma de pagamento que não é cartão e conta gerencial de despesa lançável. Etapa 2: a conta gerada fica vinculada ao plano (`contas_pagar.PlanoId`), o aporte só conta quando a conta é paga, o estorno desfaz o aporte, cancelar ou excluir a conta devolve a parcela e cancelar o plano cancela as contas em aberto (seção 16.3). Pendente (decisão de produto): gerar movimentação na retirada e definir o pagador. |
| R2-BE-09 | Corrigido em parte | Validators de tamanho para transferência, pagamento de fatura e plano; qualquer outro estouro de coluna (PostgreSQL 22001) vira 400 no `ExceptionHandlingMiddleware` em vez de 500. Os demais contratos ficam cobertos só por essa rede; validators campo a campo podem ser acrescentados aos poucos. |
| R2-BE-11 | Corrigido em parte | (a) vencidos de contas a pagar passam a ignorar a conta consolidada da fatura; (b) fechamento concorrente responde "mês já fechado" e o fechamento não recalcula o diagnóstico duas vezes. (c) Documentado: fechar o mês corrente ou futuro continua permitido — é decisão de produto. |
| R2-BE-19 | Corrigido | Validators de criação e edição de contas a pagar com as mesmas regras (precisão dos valores e soma dos rateios igual ao valor líquido). |
| R2-BE-23 | Corrigido em parte | O saldo atual da conta bancária passa a considerar movimentações até hoje, como o dashboard. Documentado: o dashboard soma só contas ativas, então inativar uma conta com saldo muda o saldo consolidado; exigir saldo zero para inativar é decisão de produto. |
| R2-BE-24 | Documentado | Compra de cartão não recebe baixa direta (R2-BE-01), logo não fica em status Parcial; o limite comprometido pelo valor cheio está correto. |
| R2-BE-25 | Documentado | Aplicação e resgate de investimento não geram movimentação: comportamento atual do módulo, a confirmar com produto. A conta bancária inativa na criação e a busca sem `PadraoLike` ficam como dívida menor. |
| R2-BE-26 | Corrigido | Enum inválido no filtro de movimentações devolve 400. |
| R2-BE-29 | Corrigido | `UpsertMetaAsync` trata a violação do índice único (corrida) recarregando e atualizando a meta. |
| R2-BE-42 | Corrigido em parte | Transferência exige contas de origem e destino ativas. Documentado: o fechamento mensal hoje não bloqueia nenhuma escrita (liquidação, edição, transferência); o bloqueio por período fechado deve ser decidido e aplicado em um ponto único para todas as escritas. |
| R2-BE-46 | Corrigido em parte | Nome de anexo acima de 255 caracteres é encurtado preservando a extensão. Documentado: marcar uma compra planejada como "Comprada" sem conta a pagar segue permitido (decisão de produto); `RealizarAsync` depende da atomicidade de `CriarAsync` de contas a pagar. |

### 14.3 Segurança, sessão e integrações

| ID | Status | O que foi feito / o que falta |
|---|---|---|
| R2-BE-10 | Corrigido | A validação da sessão a cada requisição JWT faz uma única consulta (usuário ativo, papel e sessão). Sem cache, de propósito: a revogação precisa valer na requisição seguinte. |
| R2-BE-20 | Corrigido | Criar workspace é atômico e revoga a sessão anterior por último; criar convite não revela se o e-mail tem cadastro (limite de participações conferido no aceite) e há teto de 20 convites pendentes por família. |
| R2-BE-21 | Corrigido | Políticas de limite trocadas: `SecurityController` em Standard e upload de anexos na política de upload. |
| R2-BE-30 | Corrigido | A claim `sid` é validada: logout, reuso de refresh token e troca de workspace invalidam o access token. Na rotação normal, o token anterior vale por mais 1 minuto. |
| R2-BE-32 | Corrigido | Etapa 2: exportação dos dados do titular e da família, exclusão de conta e de família com expurgo real, expurgo diário das famílias desativadas e bloqueio de login e jobs para família inativa. Ver `PRIVACIDADE_E_LGPD.md` e a seção 16.2. |
| R2-BE-34 | Corrigido em parte | No MCP, a requisição (inclusive em lote) é um turno só e o código de confirmação só vale 10 segundos depois do resumo; chamadas seguidas do modelo cliente não confirmam. Etapa 2: a API key tem escopo (`Leitura`, `Escrita`, `Worker`); a chave de leitura não escreve por nenhum caminho, inclusive ferramentas do agente (seção 16.3). Pendente: prova de presença humana (`elicitation` do MCP ou aprovação fora do canal). |
| R2-BE-38 | Corrigido | Etapa 2: escopo `Worker` na API key. A fila do Muse aceita a chave `Worker`; a chave antiga (`Legado`) segue a regra anterior, com o prefixo opcional `LlmProvider:Muse:PrefixoNomeChaveWorker`; chaves `Leitura` e `Escrita` são recusadas. A chave `Worker` não acessa o restante da API. |
| R2-BE-39 | Corrigido em parte | Cadastro do número com limite de requisições restrito e teto de códigos por número de destino. Pendente: proteção de replay no webhook de importação (timestamp assinado com janela de 5 minutos), que exige mudança coordenada com a ponte. |
| R2-BE-40 | Corrigido | O `SingleOrDefaultAsync` por e-mail saiu de `CriarConviteAsync` (R2-BE-20). Etapa 2: índice único em `lower("Email")` de `usuarios`, criado pela migration só quando não há duplicatas (seção 16.3), e o login libera o e-mail preso a uma conta antiga do mesmo endereço. |
| R2-BE-43 | Corrigido em parte | Limite Standard nas escritas pesadas sem limite próprio: pausar, retomar e gerar ocorrências de recorrência, fechar e reabrir mês. Os controllers de cadastro e o dashboard seguem só com o limite global, como os demais CRUDs (que usam a política Relaxed, de mesmo valor). |
| R2-BE-44 | Corrigido em parte | Primeiro login grava família, sessão e plano de contas em uma transação; token de convite mascarado no log de requisições. Não aplicado: apagar o cookie quando o refresh devolve 401 — na corrida benigna entre duas abas, a resposta 401 da aba perdedora apagaria o cookie recém-gravado pela vencedora. A checagem de `Origin` no refresh fica documentada: a resposta só é legível pelas origens do CORS. |
| R2-BE-45 | Documentado | Workers sem lock distribuído, `/health` anônimo com todos os checks (fora do limitador) e anti-replay de nonce em memória. A aplicação roda hoje em uma réplica. Para escalar: `pg_try_advisory_lock` por job, `/health` só de liveness com detalhes em rota protegida e anti-replay em tabela (migration). |

### 14.4 Horizonte de recorrência (R2-BE-31)

- Regra atual: as ocorrências são materializadas até o último dia do mês que fica 6 meses depois de hoje.
  Antes desta rodada o valor era um literal `AddMonths(6)` repetido em cinco serviços; agora é a constante
  `HorizonteRecorrencia.MesesAFrente` (`Application/Financeiro/Recorrencias/HorizonteRecorrencia.cs`).
- Quem estende: o `RecorrenciaMensalWorker` (a cada 4 horas) chama
  `RecorrenciaAppService.GerarOcorrenciasRecorrentesNoMesAsync`; também geram até o horizonte a criação da
  conta recorrente, a edição que cria a regra e o "Retomar".
- O endpoint "gerar ocorrências até a data" passava `AteData` direto para a geração e ignorava o horizonte em
  contas a pagar fora do cartão e em todas as contas a receber. Agora `AteData` além de
  `MesesMaximoGeracaoManual` (24 meses) devolve 400.
- Etapa 2: o horizonte passou a ser configurável por família (seção 16.1 e `RECORRENCIA.md`).

### 14.5 Limpeza, desempenho e manutenção

| ID | Status | O que foi feito / o que falta |
|---|---|---|
| R2-BE-12 | Corrigido | Testes de API para os fluxos dos achados 01 a 07 (`Rodada2ContasPagarTests`) e para os demais (`Rodada2DiversosTests`, `AuthFlowTests`, `McpEndpointTests`, `ConfirmacaoNoServidorTests`, `WhatsappVinculoServiceTests`). |
| R2-BE-13 | Corrigido | A limpeza diária expurga chaves de idempotência com mais de 7 dias. Etapa 2: a chave guarda o SHA-256 do corpo; a mesma chave com corpo diferente responde 422. Chaves gravadas antes da migration (sem hash) continuam aceitas. |
| R2-BE-14 | Documentado | Itens da fatura são filtrados, ordenados e paginados em memória. Fica como dívida de desempenho, sem defeito funcional: o serviço de faturas está sendo alterado pelo trabalho de importação/conciliação em paralelo. Mudança: levar filtro, ordenação e `Skip/Take` para o SQL e devolver só totais no detalhe. |
| R2-BE-16 | Corrigido | Jobs de status usam `IClock`, renovam o `ConcurrencyStamp` e o comentário foi corrigido. |
| R2-BE-18 | Corrigido em parte | Duplicações removidas (`EhPagamentoDeFatura`, guarda de fatura fechada, dependência sem uso). O `SaveChanges` síncrono do `AppDbContext` foi mantido: é usado pelo armazenamento de chaves do Data Protection. |
| R2-BE-27 | Documentado | Totalizadores da listagem de contas bancárias carregam o conjunto filtrado; volume pequeno por família, registrado como dívida. |
| R2-BE-28 | Corrigido | Upload lido em blocos com teto; falha ao apagar o arquivo depois da exclusão do registro é registrada em log, sem erro para o usuário. |
| R2-BE-35 | Corrigido em parte | Remover da fatura apaga os vínculos e anexos das contas excluídas; a limpeza diária recolhe vínculos de anexo cuja conta não existe mais (cobre as exclusões da importação por WhatsApp). Pendente: cota de armazenamento por família. |
| R2-BE-36 | Corrigido | Etapa 2: índices prefixados por `FamiliaId` em `contas_receber`, `movimentacoes_financeiras`, `transferencias`, `regras_recorrencia` e `pessoas`; o índice isolado de `FamiliaId` deixou de ser criado onde há composto não filtrado que começa por ele. |
| R2-BE-37 | Corrigido | Etapa 2: índice único filtrado em `(FamiliaId, MovimentacaoVinculadaId)` de `itens_conciliacao` (a migration desfaz antes os vínculos duplicados, mantendo o mais antigo), violação tratada como erro de validação, teto de 5.000 linhas por extrato e movimentações indexadas por valor antes de pontuar. |
| R2-BE-41 | Corrigido em parte | Pausar, retomar e encerrar respondem 404 quando a conta de origem não existe; retomar é atômico; limite Standard nos endpoints (R2-BE-43). A listagem segue ordenando e paginando em memória a união de contas a pagar e a receber: volume pequeno (regras por família), registrado como dívida. |
| R2-BE-47 | Corrigido | Etapa 2: índice por `OccurredAtUtc` em `audit_trail_entries`, índice em `convites_familia.EmailConvidado` e `Restrict` no lugar do `Cascade` de `ContaGerencial` para `MetaOrcamento`. |
| R2-BE-48 | Documentado | O `Task.Delay(1500)` de `BackgroundWorkersTests` comprova que o worker não age antes das migrations; trocar por um sinal determinístico exige um ponto de observação no worker. Os usos de relógio real e os testes exclusivos de PostgreSQL ficam registrados; as lacunas de teste apontadas foram cobertas (R2-BE-12), exceto a corrida de vínculo da conciliação (R2-BE-37). |

## 15. Rodada 2 — Importação de fatura

Situação dos achados R2-IMP no backend. "Frontend" indica que o que resta é trabalho de tela; o contrato que
a tela precisa já está exposto. Comportamento atual em `IMPORTACAO_E_CONCILIACAO_DE_FATURAS.md`.

| Item | Situação | O que foi feito / o que falta |
|---|---|---|
| R2-IMP-01 | Corrigido | Sugestão automática em campo próprio do item (`sugestao`, coluna `SugestaoJson`), com `origem` e `confianca`. O rascunho é só do usuário; rascunhos antigos gravados pela sugestão foram movidos pela migration. Falta a tela aplicar o campo. |
| R2-IMP-02 | Corrigido | A entrada única aceita `.ofx` (e `.csv`, `.txt`, `.pdf`), com teste no endpoint. O endpoint que recusava OFX foi removido. |
| R2-IMP-03 | Corrigido | Não existe mais conta gerencial escolhida em silêncio: o serviço que usava "a primeira folha de Despesa" foi removido e toda criação passa pela revisão, que exige rateio por item. |
| R2-IMP-04 | Corrigido | Um só fluxo (`POST /api/v1/faturas/importacoes` → revisão → lote). `importar/preview`, `importar/confirmar`, o envio por fatura e `ImportacaoFaturaService` foram removidos; as ferramentas do agente usam o mesmo fluxo. A fatura é criada quando não existe. |
| R2-IMP-05 | Corrigido | Cartão detectado pelo final lido do arquivo (ou único cartão ativo), vencimento lido ou inferido pelos dias do cartão, fatura localizada ou criada. Ambiguidade devolve os cartões candidatos. |
| R2-IMP-06 | Corrigido | `POST .../itens/lote` (vincular, criar e ignorar, até 100, resultado por item, devolve a sessão) e `PUT .../rascunhos`. Pagadores adicionais carregados numa consulta. Conflitos de serialização são repetidos e, se persistirem, respondem `409`. `ignorar` passou a ser atômico. |
| R2-IMP-07 | Corrigido | Memória vale para todos os cartões da família, com fallback no histórico de contas a pagar do estabelecimento; chave normalizada sem prefixo de intermediador, cidade e números. O histórico é lido em consultas limitadas, sem coluna indexada de estabelecimento (ver pendências). |
| R2-IMP-08 | Corrigido | `Cartao.PagadorPadraoId` opcional, devolvido na sessão (`pagadorPadraoId`) e usado pelo agente. Falta a tela usar como padrão. |
| R2-IMP-09 | Parcial | A memória guarda forma de pagamento e rateios do reembolso e os devolve nas preferências. Mostrar os campos escondidos é trabalho de tela. |
| R2-IMP-10 | Corrigido | Sufixos "Parcela n/m", "Pc. n/m" e o "nn/mm" do Bradesco saem da descrição padrão. |
| R2-IMP-11 | Pendente | Frontend (grade, filtros e lote de vários campos). O backend só fornece o endpoint de lote. |
| R2-IMP-12 | Pendente | Frontend (teclado, mobile, compartilhamento de arquivo). |
| R2-IMP-13 | Parcial | `PUT .../rascunhos` permite salvar automaticamente em lote; o salvamento automático e a retomada são da tela. |
| R2-IMP-14 | Parcial | Envio assíncrono (`202` + consulta de estado com etapa), senha informada depois sem reenviar o arquivo, vários envios em paralelo com limite de dois em processamento. Arrastar, colar e a barra de progresso são da tela. Etapa 2: o envio na fila ou em processamento pode ser cancelado (`POST .../importacoes/{id}/cancelar`). |
| R2-IMP-15 | Parcial | O envio devolve código e mensagem legível por estado (`erro.codigo`, `erro.mensagem`); os `catch {}` eram da tela do fluxo removido. |
| R2-IMP-16 | Parcial | Leitura parcial para Nubank, Mercado Pago, BMG e Bradesco mensal: itens entregues com `leituraParcial` e `diferencaLeitura`, confirmação só com aceite explícito. O OCR do Bradesco aberto e o PDF genérico continuam tudo-ou-nada: neles a divergência costuma indicar linha lida errada, não linha faltando. |
| R2-IMP-17 | Parcial | CSV: cabeçalho localizado em qualquer linha, Windows-1252, convenção de sinal deduzida, estornos mantidos, parcela lida da coluna ou do sufixo, formato de data americano só quando o arquivo inteiro o exige. OFX: `CREDIT` vira estorno. Pendente: tratamento de moeda estrangeira e IOF, parsers dedicados para outros bancos e parcela/estorno no PDF genérico. |
| R2-IMP-18 | Parcial | Sessão reaproveitada quando chegam os mesmos lançamentos em arquivo com bytes diferentes; a chave e a heurística do fluxo removido deixaram de existir (a deduplicação é o casamento da revisão mais `ChaveOrigem`). Pendente: reconhecer a mesma compra vinda de formatos diferentes quando a descrição muda. |
| R2-IMP-19 | Parcial | Conta com parcela divergente vira candidato "a conferir" (vínculo com `aceitarParcelaDivergente`); identidade por semelhança; pré-seleção só com identidade ou data idêntica. Pendente: candidatos da competência vizinha e tolerância percentual para compra internacional — mudam quais contas entram numa fatura e pedem decisão de produto. |
| R2-IMP-20 | Pendente | Frontend. As rotas antigas que a página órfã chamava não existem mais. |
| R2-IMP-21 | Parcial | A sessão devolve `cartaoId` e `pagadorPadraoId` e o lote devolve a sessão atualizada, evitando recargas. Reduzir os GETs de cadastro é da tela. |
| R2-IMP-22 | Corrigido (doc) | A documentação separa leitura (sem IA) de sugestão de preenchimento (pode usar IA). O texto da tela é do frontend. |

Pendências de backend que ficaram registradas:

- Coluna indexada com a chave do estabelecimento em `contas_pagar` (hoje o histórico é normalizado em memória
  sobre uma janela limitada de contas da família).
- Migração em massa das chaves antigas da memória. Não feita na etapa 2: a chave nova é calculada a partir da
  descrição original, que a linha antiga não guarda; a leitura continua encontrando a chave antiga e a regrava
  quando o item é confirmado de novo.

O cancelamento de envio, a limpeza dos registros terminados e a leitura dos parâmetros do executor pela
configuração foram feitos na etapa 2 (seção 16.5).

## 16. Rodada 2 — Etapa 2

Itens que dependiam de migration ou de decisão do responsável pelo produto. O contrato dos endpoints novos está
no OpenAPI (`contracts/openapi.json`).

### 16.1 Horizonte de recorrência por família

- `familias` ganhou `HorizonteRecorrenciaMeses` (padrão 6, de 1 a 24) e `HorizonteRecorrenciaGerarTodas`.
  Famílias existentes ficam com 6 meses, o comportamento anterior.
- "Gerar todas" vai até a data fim de cada regra, com teto de 60 meses a partir de hoje; regra sem data fim
  fica nesse teto e avança mês a mês.
- `GET /api/v1/recorrencias/configuracao` (qualquer membro) e `PUT` (administrador). Aumentar gera na hora as
  ocorrências que faltam; diminuir não apaga nem cancela o que já foi gerado.
- Todos os pontos de geração (criação, edição, retomar, worker, item de fatura) leem a configuração da
  família. Detalhes em `RECORRENCIA.md`.

### 16.2 LGPD

- Exportação pessoal (JSON) e da família (ZIP com um JSON por tabela e os anexos).
- Exclusão de conta e de família com confirmação digitada e, no login pelo Google, `id_token` recente da
  mesma conta. Sem carência: imediata e irreversível.
- O expurgo apaga por `FamiliaId` todas as tabelas da família (lista tirada do modelo) e o conteúdo dos
  arquivos. Ficam: a trilha de auditoria sem autor e sem conteúdo, pelo prazo de retenção, e a linha de
  `usuarios` anonimizada.
- A limpeza diária repete o expurgo de qualquer família desativada.
- `DELETE /api/v1/privacidade/dados` foi removido. Detalhes em `PRIVACIDADE_E_LGPD.md`.

### 16.3 Migrations pendentes da rodada 2

| Migration | Conteúdo |
|---|---|
| `FamiliaHorizonteRecorrencia` | Duas colunas com valor padrão em `familias`. |
| `LgpdExpurgoFamiliaEAuditoria` | `familias.DesativadaEmUtc` e `audit_trail_entries.FamiliaId` (anulável, com índice), preenchido por SQL quando a origem é conhecida. |
| `R2IndicesPorFamiliaEIntegridade` | Índices por `FamiliaId` (R2-BE-36), índice único de vínculo da conciliação (R2-BE-37), índices de auditoria e convites e `Restrict` em metas (R2-BE-47), índice único do e-mail (R2-BE-40). |
| `R2IdempotenciaEscopoApiKeyEPlano` | `chaves_idempotencia.HashCorpo`, `api_keys.Escopo` (padrão `Legado`) e `contas_pagar.PlanoId` com chave estrangeira e índice filtrado. |

Cuidados com o banco em produção:

- Só colunas novas anuláveis ou com valor padrão constante: não reescrevem a tabela.
- Os índices são criados sem `CONCURRENTLY`, como no restante do repositório; a escrita na tabela fica
  bloqueada durante a criação, o que é breve no volume atual.
- Vínculos duplicados de conciliação: a migration mantém o vínculo mais antigo de cada movimentação e, nos
  demais itens, limpa o vínculo e guarda a movimentação como sugestão. Nenhuma linha é apagada.
- E-mail único: se houver e-mails repetidos (sem diferenciar maiúsculas), a migration **não cria** o índice e
  registra um aviso. Depois de resolver as duplicatas, criar à mão:
  `CREATE UNIQUE INDEX IF NOT EXISTS "UX_usuarios_Email_normalizado" ON usuarios (lower("Email"));`
- Os testes `MigrationsComDadosTests` aplicam as migrations sobre um banco com dados (inclusive duplicatas).

API key com escopo:

- `Leitura`: só consulta, inclusive pelo agente e pelo MCP. `Escrita`: o mesmo acesso de antes. `Worker`: só a
  fila do Muse. Chaves criadas sem informar escopo nascem com `Escrita`.
- Chaves anteriores à migration ficam com `Legado` e mantêm exatamente o comportamento anterior.

### 16.4 Acréscimos de API

- Lista de contas a pagar devolve `cartaoId`, `faturaCartaoId`, `planoId` e `ehContaDaFatura`.
- `POST /api/v1/contas-pagar/liquidar-lote` e `POST /api/v1/contas-receber/liquidar-lote`: até 100 contas,
  cada uma liquidada pelo saldo em aberto em sua própria transação, com resultado por item. A falha de uma não
  desfaz as outras.
- `POST /api/v1/alertas/push/subscriptions/remover-dispositivo`: remove, no logout, a inscrição de push do
  dispositivo (pelo `endpoint`), só do usuário autenticado.
- Recorrências devolvem `pessoaId` e `pessoaSecundariaId` (o responsável: pagador da conta a pagar ou
  recebedor da conta a receber).

### 16.5 Importação de fatura

- `POST /api/v1/faturas/importacoes/{id}/cancelar`: cancela o envio na fila, aguardando senha ou em
  processamento. O executor confere o cancelamento antes de detectar a fatura e ao encerrar, e descarta o
  resultado. O arquivo é apagado. Envio já terminado responde 422.
- A limpeza diária remove os registros terminados há mais de `RetencaoDados:ImportacoesFaturaTerminadasDias`
  (padrão 30). A sessão de revisão criada pelo envio não é afetada.
- `ImportacaoFatura:Trabalhador` (`MaximoSimultaneos`, `ValidadeDoProcessamento`, `Intervalo`) e
  `ImportacaoFatura:Sugestoes:LimiteNoEnvio` vêm da configuração; valores fora da faixa são ajustados
  (1 a 8 simultâneos, validade mínima de 1 minuto, intervalo mínimo de 1 segundo).

### 16.6 O que ficou de fora

- Migração em massa das chaves antigas da memória de estabelecimentos (ver seção 15).
- R2-BE-08: movimentação na retirada do plano e definição do pagador (decisão de produto).
- R2-BE-34: prova de presença humana na confirmação pelo MCP.
- R2-BE-35: cota de armazenamento por família.
- R2-BE-39: proteção de replay no webhook de importação (depende da ponte).
