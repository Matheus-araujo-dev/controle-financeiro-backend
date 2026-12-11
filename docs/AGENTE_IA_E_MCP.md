# Agente de IA operacional e servidor MCP

Este documento descreve como a LLM opera o sistema (chat interno, WhatsApp e
agentes externos via MCP) e as regras que garantem lançamentos corretos.

## Visão geral

```
Chat / WhatsApp ─┐
                 ├─> FinanceAgentService ─┐
Agente externo ──┴─> McpServidor ─────────┴─> IExecutorFerramentas ─> IFinanceTool
                                                  │                      ├─ consultas (buscar_*, listar_*...)
                                                  │                      └─ OperacaoTool (escrita guiada)
                                                  └─ ResolvedorArgumentos (nome → ID)
```

* **Um único pipeline** (`ExecutorFerramentas`): valida o JSON, troca nomes por
  IDs (`ResolvedorArgumentos`), executa e converte exceções em erros
  estruturados (`codigo`, `opcoes`, `proximoPasso`). Chat e MCP se comportam igual.
* **Regras de negócio não são duplicadas**: as operações delegam para os mesmos
  serviços das telas (`ContaPagarCriacaoService`, liquidação, transferências),
  gravando `Origem = AgenteIA`.

## Operações guiadas (escrita)

| Ferramenta             | O que faz                                     |
|------------------------|-----------------------------------------------|
| `criar_lancamento`     | Despesa (à vista, parcelada, no cartão, já paga) |
| `criar_recebimento`    | Receita (à vista, parcelada, já recebida)     |
| `liquidar_lancamento`  | Baixa total/parcial de conta a pagar/receber  |
| `criar_transferencia`  | Transferência entre contas bancárias          |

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
* Visualizadores não executam operações de escrita (`PERMISSAO`).

## Servidor MCP

* **Endpoint**: `POST /api/v1/mcp` (Streamable HTTP, sem sessão, respostas JSON).
  `GET`/`DELETE` retornam 405.
* **Protocolo**: JSON-RPC 2.0, versões `2025-06-18`, `2025-03-26`, `2024-11-05`.
  Métodos: `initialize`, `ping`, `tools/list`, `tools/call`,
  `resources/list`, `prompts/list`. Lotes e notificações (202) suportados.
* **Autenticação**: JWT do app **ou** API key (criada em *Configurações → API keys*):
  * `Authorization: Bearer cfk_...` (formato padrão de clientes MCP), ou
  * `X-Api-Key: cfk_...`.
  A chave opera no workspace dela; o papel padrão `Agente` atua como Membro.
* **Segurança**: header `Origin` só é aceito se estiver em `Cors:AllowedOrigins`
  (proteção contra DNS rebinding), `MCP-Protocol-Version` inválido → 400,
  corpo limitado a 1 MB, rate limit padrão da API.
* **Ferramentas**: as mesmas do chat, exceto as que dependem de anexo
  (`ler_documento_anexo`, `iniciar_conciliacao_*`). `annotations.readOnlyHint`
  marca consultas; arquivos gerados (planilhas/PDF) voltam como `resource_link`.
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
