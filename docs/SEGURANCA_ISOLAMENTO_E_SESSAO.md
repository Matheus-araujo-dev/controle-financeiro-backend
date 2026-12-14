# Segurança: isolamento entre famílias e sessão

Regras atuais de isolamento por workspace (família) e de sessão. O histórico de validação da primeira entrega
(09/2026) está no git.

## Isolamento por workspace

- `AppDbContext`: consultas de entidades de tenant (`ITenantEntity`) retornam zero linhas quando o workspace
  está ausente ou vazio; com workspace definido, filtram por `FamiliaId`. Ausência de identidade nunca vira
  acesso global.
- Gravação: uma entidade de tenant nova recebe o workspace corrente quando vem sem `FamiliaId`; se continuar
  sem workspace, ou se vier de outro workspace, o `SaveChanges` lança erro em vez de gravar.
- Jobs (recorrência, atualização de status, transição de futuro, alertas de e-mail/push/WhatsApp) enumeram as
  famílias e processam cada workspace num escopo de DI/`DbContext` próprio. A falha de um workspace é
  registrada e não contamina o próximo; o cancelamento é propagado.
- Webhooks autenticados fazem um único lookup global, pelo telefone normalizado e ativo, e definem o workspace
  antes de qualquer consulta financeira. Remetente sem vínculo é recusado, salvo em desenvolvimento com
  `Identidade:AceitarRemetenteDesconhecidoNaFamiliaPadrao=true`.
- O cache de lookups separa as entradas por workspace, inclusive quando um mesmo escopo troca de workspace.
- Registros legados sem dono identificável continuam no banco, mas fora das consultas operacionais; atribuí-los
  exige identificar o proprietário, sem suposição automática.

## Sessão

- Access token JWT de curta duração com a claim `sid` (id do refresh token). A cada requisição, o servidor
  confere no banco, em uma única consulta, se o usuário continua ativo, se é membro do workspace com o mesmo
  papel e se a sessão do `sid` não foi revogada; remover ou rebaixar um membro, sair (logout), trocar de
  workspace ou a detecção de reuso têm efeito imediato também sobre o access token em uso. Na rotação normal
  do refresh token, o access token anterior ainda vale por 1 minuto, para não derrubar requisições em
  andamento.
- Refresh token em cookie HttpOnly, guardado só como hash. A rotação usa `RevogadoEmUtc` como token de
  concorrência: dois pedidos simultâneos com o mesmo token não geram dois sucessores.
- Reuso: apresentar um refresh token já trocado revoga todas as sessões ativas do usuário.
- Trocar ou criar workspace revoga o refresh token atual antes de emitir o novo. Logout exige origem do próprio
  site.
- Remover um membro revoga os refresh tokens dele.
- Criar workspace grava família, plano de contas padrão e nova sessão em uma transação, e só então revoga a
  sessão anterior. O primeiro login grava usuário, família e plano de contas juntos.
- Convites: criar um convite não consulta se o e-mail já tem cadastro (o limite de participações é conferido
  no aceite) e cada família pode ter até 20 convites pendentes. O token do convite é mascarado no log de
  requisições.
- Login Google: exige `email_verified`; o `nonce`, quando enviado pelo cliente, precisa bater com o do ID token
  e só pode ser usado uma vez. Convites pendentes não são aceitos automaticamente: aparecem em
  `GET /api/v1/familias/convites-recebidos` para aceite explícito, e o aceite por token confere o e-mail do
  convidado. A família padrão só é entregue ao e-mail de `Identidade:FamiliaPadraoEmailDono`.
- Limpeza diária (`LimpezaSegurancaWorker`): apaga refresh tokens vencidos, confirmações do agente vencidas,
  chaves de idempotência com mais de 7 dias, vínculos de anexo cuja conta não existe mais e arquivos gerados
  pelo agente além da retenção.
- WhatsApp: o cadastro do número tem limite de requisições restrito e, além do intervalo de 1 minuto por
  usuário, no máximo 2 outras contas conseguem mandar código ao mesmo número dentro desse intervalo.

## Família desativada e LGPD

- `Familia.Ativa = false` é respeitado em todos os pontos de entrada: login e troca de workspace ignoram a
  família, a validação da sessão a cada requisição recusa o access token em uso, a API key da família não
  autentica e os jobs por família (`WorkspaceJobRunner`) pulam famílias inativas.
- Exportação e exclusão de dados (`/api/v1/privacidade`) ficam sob o limite "Strict", não aceitam API key e
  são registradas na auditoria. As exclusões pedem confirmação digitada e, com login Google, um `id_token`
  da mesma conta emitido há no máximo 10 minutos. Detalhes do que é apagado, anonimizado e mantido em
  [PRIVACIDADE_E_LGPD.md](PRIVACIDADE_E_LGPD.md).
- A limpeza diária também expurga famílias desativadas que ainda tenham dados.
- A trilha de auditoria guarda a família de cada linha (`FamiliaId`), o que permite anonimizar a trilha de uma
  família expurgada sem tocar as demais.

## Compatibilidade

Migrations de segurança são aditivas. Fixtures de teste que chamam serviços sem contexto HTTP definem o
workspace explicitamente; testes dedicados usam contexto anônimo para comprovar o isolamento fechado.
