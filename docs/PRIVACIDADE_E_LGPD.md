# Privacidade e LGPD

Este documento descreve como o backend atende aos direitos do titular previstos na LGPD
(Art. 18): acesso/portabilidade (exportação) e eliminação (exclusão de conta e de família).
Ele diz, tabela por tabela, o que é **apagado**, o que é **anonimizado** e o que é **mantido**.

Código: `PrivacidadeController`, `PrivacidadeAppService`, `DadosFamilia`, `AuditoriaPrivacidade`,
`LimpezaPeriodicaService`.

## 1. Endpoints

Todos em `/api/v1/privacidade`, autenticados, sob o limite de requisições "Strict"
(5 por minuto) e **recusados para API key** — só o login de uma pessoa exerce esses direitos.
Visualizadores também podem usar os endpoints pessoais (exportar e excluir a própria conta).

| Método e rota | Quem | O que faz |
| --- | --- | --- |
| `GET /exportacao` | qualquer usuário | JSON com os dados pessoais do próprio usuário |
| `GET /exportacao/familia` | administrador da família corrente | ZIP com os dados financeiros da família |
| `POST /exclusao-conta` | qualquer usuário | exclui a própria conta |
| `POST /exclusao-familia` | administrador da família corrente | exclui a família corrente |

O endpoint antigo `DELETE /api/v1/privacidade/dados` foi removido: não pedia confirmação e não
apagava os dados da família.

## 2. Exportação

### 2.1 Dados pessoais (`GET /exportacao`)

Arquivo `meus-dados-<data>.json` com: perfil (nome, e-mail, avatar, datas), participações em
famílias (família, papel), sessões (datas de criação, expiração e revogação — nunca o token),
vínculos de WhatsApp e configurações de alerta, preferências de notificação, inscrições de push
(endpoint, sem as chaves), conversas com o assistente (com as mensagens), convites enviados para o
e-mail do usuário ou aceitos por ele e alertas enviados a ele.

A consulta filtra sempre pelo id do usuário autenticado; não há parâmetro para pedir os dados de
outra pessoa.

### 2.2 Dados da família (`GET /exportacao/familia`)

Só o administrador. ZIP `familia-<id>-<data>.zip` com:

- `manifesto.json` — data, família, tabelas e quantidade de linhas, anexos incluídos e omitidos;
- `dados/<tabela>.json` — um arquivo por tabela da família (contas a pagar e a receber,
  movimentações, transferências, cartões, faturas, categorias, pessoas, recorrências, metas,
  planos, importações, conciliações, memória de estabelecimentos etc.);
- `dados/membros.json` — membros da família (nome, e-mail, papel);
- `anexos/<id>-<nome>` — os arquivos anexados, até 200 MB no total; o que passar disso é listado
  no manifesto como omitido.

A lista de tabelas vem do modelo do banco (toda entidade com `FamiliaId`), então uma tabela nova
entra na exportação sem código adicional. Ficam **fora** da exportação da família:

- dados pessoais de outros membros (inscrições de push, preferências de notificação, WhatsApp,
  conversas com o assistente) — cada um exporta os seus em `GET /exportacao`;
- registros técnicos (chaves de idempotência, fila do assistente, conteúdo bruto de arquivos);
- qualquer coluna com segredo (hash, token, chave protegida).

As duas exportações são registradas na trilha de auditoria (`ExportacaoDadosPessoais`,
`ExportacaoDadosFamilia`) com autor, data e família.

## 3. Exclusão

### 3.1 Confirmação (proteção contra uso acidental ou hostil)

As duas exclusões exigem **duas** coisas:

1. **Confirmação digitada** (`confirmacao`): o e-mail da conta (exclusão de conta) ou o nome
   exato da família (exclusão de família). Erro: 400.
2. **Reautenticação** (`idToken`), quando o login é pelo Google (`Auth:Mode = SelfJwt`): um
   `id_token` do Google da **mesma conta**, emitido há no máximo 10 minutos. Sem o token ou com
   token antigo: 400; token de outra conta: 403. Assim um access token roubado, sozinho, não
   exclui nada.

Não há período de carência: a exclusão é imediata e irreversível. A decisão foi evitar um estado
intermediário ("exclusão agendada") que exigiria cancelar, lembrar e reativar; a proteção contra
engano fica na confirmação dupla acima. O frontend deve avisar que não há como desfazer e
oferecer a exportação antes.

### 3.2 Exclusão de conta (`POST /exclusao-conta`)

Numa única transação:

| Dado | Destino |
| --- | --- |
| `usuarios` (nome, e-mail, avatar, identificador do Google) | **anonimizado**: e-mail vira `usuario-removido-<id>@anonimizado.local`, demais campos pessoais são limpos (nome vira "Usuário Removido"), conta fica inativa |
| `refresh_tokens` do usuário | **revogados** (sessões encerradas na hora) |
| `membros_familia` do usuário | **apagados** |
| vínculos e alertas de WhatsApp, inscrições de push, preferências de notificação | **apagados** |
| conversas com o assistente (mensagens e chamadas de ferramenta) e confirmações pendentes | **apagadas** |
| alertas enviados ao usuário | **apagados** |
| convites enviados para o e-mail do usuário ou aceitos por ele | **apagados** |
| trilha de auditoria | autor trocado pelo e-mail anonimizado; conteúdo (antes/depois) das linhas do usuário e dos registros apagados acima é **removido** |

A linha de `usuarios` é mantida anonimizada (e não apagada) porque registros de famílias que
continuam existindo apontam para o id do usuário (quem criou, quem aceitou).

Regras:

- **Família em que o usuário é o último membro**: é encerrada e expurgada (seção 3.4).
- **Família com outros membros**: continua existindo; os dados financeiros são da família, não do
  usuário, e permanecem.
- **Único administrador de uma família com outros membros**: 422. É preciso tornar outro membro
  administrador (ou excluir a família) antes; nada é alterado.

### 3.3 Exclusão de família (`POST /exclusao-familia`)

Só o administrador. A família é encerrada e expurgada (seção 3.4). As contas de usuário dos
membros continuam existindo; quem tinha esta família como ativa escolhe ou cria outra no próximo
login.

### 3.4 Encerramento e expurgo de uma família

**Encerramento** (na transação da exclusão, efeito imediato): `familias.Ativa = false` com
`DesativadaEmUtc`, participações apagadas, vínculos de WhatsApp apagados, API keys revogadas.

**Expurgo** (logo em seguida, em transação própria): `DELETE` por `FamiliaId` em **todas** as
tabelas da família — a lista vem do modelo do banco, então tabelas novas entram sozinhas. Isso
inclui contas, movimentações, transferências, cartões, faturas, categorias, pessoas, recorrências,
metas, planos, anexos **e o conteúdo dos arquivos** (`arquivos_armazenados`), convites (com
e-mail), API keys, inscrições de push, vínculos e mensagens de WhatsApp, memória de
estabelecimentos, sessões de importação e seus arquivos, conciliações, conversas com o
assistente e chaves de idempotência. Por fim a linha de `familias` é apagada.

- A ordem dos `DELETE` respeita as chaves estrangeiras (dependentes primeiro); em ciclo, a
  referência opcional é anulada antes.
- O expurgo **recusa família ativa**: só roda depois do encerramento.
- Com o armazenamento em disco (só desenvolvimento), os arquivos de anexo são apagados em seguida.
- Se o expurgo falhar, a família já está sem acesso e a resposta informa
  `familiasComExpurgoPendente`; a limpeza diária (`LimpezaPeriodicaService`) repete o expurgo de
  toda família desativada pelo fluxo de exclusão (as que têm `DesativadaEmUtc`). Famílias
  desativadas antes de o expurgo existir ficam sem essa data: continuam sem acesso e com os dados
  guardados, e só são apagadas por decisão manual.

### 3.5 O que é mantido

| Dado | Por quê | Até quando |
| --- | --- | --- |
| Trilha de auditoria da família expurgada, **sem autor e sem conteúdo** (`ExecutedBy = "anonimizado"`, antes/depois nulos; ficam entidade, id, ação e data) | prestação de contas e investigação de incidentes | retenção da auditoria: 1 ano (`RetencaoDados:AuditoriaDias`) |
| Registro do próprio pedido (`ExclusaoConta`, `ExclusaoFamilia`) na auditoria | comprovar que o pedido foi atendido | 1 ano |
| Linha de `usuarios` anonimizada | integridade de referências em famílias que continuam | indefinido (sem dado pessoal) |
| Dados financeiros de famílias com outros membros | pertencem à família | enquanto a família existir |
| Logs da aplicação | operação; não gravam conteúdo financeiro | retenção da plataforma |
| Backups do banco | recuperação de desastre | ciclo de backup do provedor |

## 4. Família desativada

`Familia.Ativa = false` bloqueia tudo, mesmo antes de o expurgo terminar:

- login e troca de família ignoram a família desativada;
- a sessão em uso é recusada na requisição seguinte (validação do token);
- API key de família desativada não autentica;
- os jobs por família (`WorkspaceJobRunner`: recorrência, status de contas, alertas) pulam
  famílias inativas.

## 5. Isolamento entre famílias

As consultas de exportação e expurgo ignoram o filtro global de tenant de propósito (precisam
alcançar dados pessoais em outras famílias do mesmo usuário, ou rodar sem sessão na limpeza), e
por isso **sempre** filtram explicitamente pelo usuário autenticado ou pela família cujo papel de
administrador foi conferido. Os testes em `LgpdExportacaoEExclusaoTests` criam duas famílias e
verificam que a exportação de uma não traz nada da outra e que o expurgo de uma não toca a outra.
