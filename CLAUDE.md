# Instruções para o Claude

Leia também AGENTS.md (se existir).

## Regra de paridade: tela = API = MCP (obrigatória)

O comportamento do sistema é **um só**, seja usado pela tela, pela API ou pelo MCP (IA). Não pode haver brecha.

- **Regra de negócio mora no backend**, num único serviço/consulta compartilhado. Tela, API e MCP chamam o mesmo serviço; nada de SQL ou cálculo duplicado por canal.
- **Validações iguais**: campo obrigatório na tela é obrigatório na API e no MCP (e vice-versa). O front pode repetir a validação para UX, mas o backend é quem garante.
- **Efeitos iguais**: se editar algo na tela dispara propagação, atualização de modelo, auditoria, recálculo ou aviso, o MCP e a API fazem exatamente o mesmo (mesmos escopos, mesmas prévias, mesmos avisos).
- **Números iguais**: totais e relatórios vêm da mesma regra; todo total exibido precisa ter a lista de lançamentos que o compõe somando exatamente o valor.
- **Toda mudança** (feature ou correção) entrega no mesmo PR: backend + tela + ferramenta MCP + manual (`ManualCompleto.md` e páginas do MCP) + testes de paridade (mesma entrada pela tela/API e pelo MCP produz o mesmo resultado).
- PR que muda comportamento num canal sem cobrir os outros **não deve ser mergeado**.
