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

## Paridade total MCP = tela (obrigatória)
- O MCP tem que ser **idêntico** ao uso da tela: cada botão, cada filtro, cada ação, cada regra de negócio, cada validação, cada aviso/prévia/confirmação e cada efeito colateral que existe na tela existe no MCP, com o mesmo resultado.
- **Toda mudança no sistema** atualiza, no mesmo PR: o manual do sistema (`ManualCompleto.md`), o manual do MCP (páginas em `FinanceAI/Manual/Conteudo` e descrições das ferramentas) e os testes de paridade tela/API/MCP.


### Exceções à paridade MCP (decididas pelo dono)
Ficam **fora do MCP** por segurança, só na tela: gestão de **Família** (criar espaço, renomear, convidar, remover membro, mudar papel, links de convite, aceitar convite), **chaves de API e configuração da IA**, e **privacidade/LGPD** (exportar e excluir dados/conta). Essas exceções devem estar documentadas no manual do MCP.
## PWA = Web (obrigatória)
- Toda funcionalidade nova ou alteração na versão web tem que ser refletida no PWA/mobile no mesmo PR (layout mobile, bottom sheets, cards, ações, filtros). Nada entra só no web.

## Release
- Passou no CI do `develop` (tudo verde) → **publicar em produção na sequência** (PR `develop` → `main`, merge, conferir CI da `main` e deploy no Railway/Vercel). Não deixar nada parado em develop.
- Ao fim de cada dia de trabalho, entregar release notes do que subiu para produção.
