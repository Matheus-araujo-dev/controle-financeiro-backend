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
  confere no banco se o usuário continua ativo e membro do workspace com o mesmo papel; remover ou rebaixar um
  membro tem efeito imediato (o frontend renova a sessão ou é deslogado).
- Refresh token em cookie HttpOnly, guardado só como hash. A rotação usa `RevogadoEmUtc` como token de
  concorrência: dois pedidos simultâneos com o mesmo token não geram dois sucessores.
- Reuso: apresentar um refresh token já trocado revoga todas as sessões ativas do usuário.
- Trocar ou criar workspace revoga o refresh token atual antes de emitir o novo. Logout exige origem do próprio
  site.
- Remover um membro revoga os refresh tokens dele.
- Login Google: exige `email_verified`; o `nonce`, quando enviado pelo cliente, precisa bater com o do ID token
  e só pode ser usado uma vez. Convites pendentes não são aceitos automaticamente: aparecem em
  `GET /api/v1/familias/convites-recebidos` para aceite explícito, e o aceite por token confere o e-mail do
  convidado. A família padrão só é entregue ao e-mail de `Identidade:FamiliaPadraoEmailDono`.
- Limpeza diária (`LimpezaSegurancaWorker`): apaga refresh tokens vencidos, confirmações do agente vencidas e
  arquivos gerados pelo agente além da retenção.

## Compatibilidade

Migrations de segurança são aditivas. Fixtures de teste que chamam serviços sem contexto HTTP definem o
workspace explicitamente; testes dedicados usam contexto anônimo para comprovar o isolamento fechado.
