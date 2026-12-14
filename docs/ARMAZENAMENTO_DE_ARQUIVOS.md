# Armazenamento de arquivos

O container do Railway não tem volume: o disco (`/app/App_Data`) é apagado a cada deploy. Por isso
(ARQ-02) o conteúdo dos arquivos fica no próprio PostgreSQL de produção, sem serviço ou conta novos.

## O que fica no banco

Tabela `arquivos_armazenados` (migration `AddArquivosArmazenados`):

| Coluna | Conteúdo |
| --- | --- |
| `Id` | Id do anexo, da importação ou o `fileId` do link do agente |
| `FamiliaId` | família (workspace) dona do arquivo, com o filtro global de tenant |
| `Categoria` | `anexo`, `importacao-whatsapp` ou `agente` |
| `NomeArquivo`, `ContentType`, `TamanhoBytes`, `Sha256`, `CreatedAtUtc` | metadados |
| `Conteudo` | `bytea` com `STORAGE EXTERNAL` (sem compressão TOAST) |

Índices: `FamiliaId` e (`Categoria`, `CreatedAtUtc`). A entidade `ArquivoArmazenado` é de
infraestrutura: não é `AuditableEntity`, então o conteúdo nunca vai para a trilha de auditoria.

## Abstrações

As interfaces da Application não mudaram de papel; só a implementação padrão:

| Interface | Banco (padrão) | Local (desenvolvimento) |
| --- | --- | --- |
| `IAnexoFileStorage` | `BancoAnexoFileStorage` | `LocalAnexoFileStorage` |
| `IFileStorage` (importações do WhatsApp) | `BancoImportFileStorage` | `LocalImportFileStorage` |
| `IAgentFileService` (arquivos gerados pelo agente) | `BancoAgentFileService` | `LocalAgentFileService` |

A escolha é por configuração: `Armazenamento:Provedor` = `Banco` (padrão) ou `Local` (grava em
`App_Data`, útil para inspecionar arquivos em desenvolvimento). Em produção não configure nada.

O registro de negócio guarda uma chave opaca, `banco:{id}` (em `Anexo.CaminhoArquivo` e
`ImportacaoWhatsapp.CaminhoArquivo`). Quem lê ou apaga passa a chave de volta para a interface.

`IFileStorage` ganhou `AbrirLeituraAsync` (usado pelo `DefaultDocumentExtractor`, que antes lia
um caminho em disco) e `RemoverAsync` (para a retenção dos arquivos de importação).

## Isolamento por família

- Anexos e importações: a leitura consulta os metadados pelo `DbSet` com o filtro global de tenant.
  Sem workspace corrente, ou com outro workspace, o arquivo não é encontrado.
- A exclusão com workspace corrente só apaga arquivo daquela família; sem workspace (rotina de
  retenção) apaga pela chave, que só vem de um registro do banco.
- Arquivos do agente: o link `/api/v1/agente/arquivos/{fileId}/{nome}` é anônimo (WhatsApp e MCP),
  então o acesso exige o par exato id aleatório + nome e a categoria `agente`; um anexo com o mesmo
  id não é servido por esse link.

## Leitura em blocos e limites

- A gravação usa `INSERT` direto (não passa pelo change tracker: salvar um arquivo não grava
  alterações pendentes de quem chamou). O conteúdo chega em memória já limitado: 10 MB em anexos e
  importações, teto geral de 25 MB por arquivo.
- A leitura usa `ConteudoArquivoBancoStream`, um stream posicionável que busca blocos de 1 MB com
  `substr("Conteudo", início, tamanho)`. Downloads de anexo (inclusive com `Range`) não carregam o
  arquivo inteiro; o extrator de importação lê até 10 MB.
- OCR (Tesseract) e `pypdf` precisam de caminho em disco: recebem o conteúdo do upload e gravam em
  um diretório temporário (`Directory.CreateTempSubdirectory`, sob `Path.GetTempPath()`), apagado ao
  terminar ou falhar.

## Exclusão e limpeza

- Excluir o último vínculo de um anexo apaga o registro e o conteúdo. Na inclusão, se o
  `SaveChanges` do anexo falhar, o conteúdo recém-gravado é apagado. Se apagar o conteúdo falhar
  depois de o registro já ter saído, a falha é registrada em log e a exclusão não é desfeita.
- O vínculo é polimórfico (sem chave estrangeira para a conta). Remover parcelas da fatura apaga os
  vínculos das contas excluídas na mesma gravação (`AnexoLimpeza`); os demais caminhos que excluem
  contas fisicamente são cobertos pela limpeza diária, que recolhe os vínculos cujo dono não existe
  mais e o anexo que ficar sem vínculo.
- O upload lê o arquivo em blocos com teto de tamanho e tem limite de requisições próprio (10/min);
  nomes acima de 255 caracteres são encurtados preservando a extensão.
- Arquivos do agente: a limpeza diária (`LimpezaPeriodicaService`, SEG-16) chama
  `IAgentFileService.RemoverAnterioresAsync` e apaga os da categoria `agente` com mais de 7 dias.
- Arquivos de importação: a retenção de 90 dias (SEG-38) deve chamar `IFileStorage.RemoverAsync`
  com o `CaminhoArquivo` de cada importação vencida. Não há outra limpeza dessa categoria.

## Arquivos antigos

Registros criados antes desta mudança apontam para `App_Data/...`, que se perde no deploy. Eles não
são migrados: o download de um anexo assim responde 404 com a mensagem "O arquivo deste anexo não
está mais disponível. Envie-o novamente." (antes era 500), e a extração de uma importação assim
registra "Arquivo informado não foi encontrado para extração.".

## Custo e operação

O conteúdo ocupa espaço do PostgreSQL existente (backups incluídos). Os limites de upload seguram o
crescimento e os arquivos do agente saem em 7 dias. Para acompanhar:
`SELECT "Categoria", count(*), pg_size_pretty(sum("TamanhoBytes")) FROM arquivos_armazenados GROUP BY 1;`
