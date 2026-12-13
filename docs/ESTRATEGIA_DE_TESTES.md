# Estratégia de testes

## Suítes

| Projeto | O que cobre | Banco |
|---|---|---|
| `Domain.Tests` | Invariantes e cálculos das entidades (dinheiro, parcelas, fatura, recorrência) | Nenhum |
| `Application.Tests` | Serviços e regras de aplicação com dublês (agente, confirmação, importação, alertas) | Nenhum |
| `Infrastructure.Tests` | `AppDbContext` (auditoria, filtro de tenant, concorrência), modelo das migrations, leitores de PDF/OCR, armazenamento | SQLite em memória; o modelo é conferido contra o provider do PostgreSQL |
| `Api.Tests` | Fluxos HTTP ponta a ponta com `CustomWebApplicationFactory`: autenticação, papéis, isolamento entre famílias, contrato OpenAPI | PostgreSQL real (SQLite como fallback) |

A maior parte das regras críticas (fatura, liquidação, isolamento, agente) é verificada pela API, porque o
comportamento depende da composição de serviços, filtros e banco. Regras puras ficam no domínio.

## Banco nos testes

- `CF_TEST_POSTGRES`: connection string com o marcador `{DB}`, trocado por um banco criado e apagado por fábrica
  de teste. Ex.: `Host=localhost;Port=5432;Database={DB};Username=postgres;Password=...`. Não há senha padrão:
  sem a variável (ou com o servidor fora do ar) a suíte usa SQLite em memória e avisa isso na saída.
- `CF_TEST_FORCE_SQLITE=1`: força SQLite em memória. Testes marcados com `[PostgresFact]` são pulados nesse
  modo, e o resultado não substitui a execução em PostgreSQL.
- No CI (`CI=true`) ou com `CF_TEST_REQUIRE_POSTGRES=1`, o PostgreSQL é obrigatório: sem `CF_TEST_POSTGRES`,
  com o servidor fora do ar ou com `CF_TEST_FORCE_SQLITE=1`, a suíte falha em vez de cair para SQLite
  (`TestDatabaseProvider`, coberto por `TestDatabaseProviderTests`).
- Cada fábrica cria o schema uma vez (no `CreateHost`). Entre testes, `ResetDatabaseAsync` faz `TRUNCATE ...
  RESTART IDENTITY CASCADE` das tabelas, preservando `__EFMigrationsHistory`, as chaves do Data Protection e as
  tabelas com seed do modelo (`TestDatabaseReset`). Se o seed foi alterado por um teste, o banco é recriado.
- As classes da `Api.Tests` rodam em paralelo (uma coleção por classe, cada uma com o próprio banco); os testes
  de uma mesma classe continuam em sequência. A suíte leva cerca de 3 minutos.
- `Persistence/MigrationsEmBancoVazioTests` aplica as migrations num banco vazio pelo mesmo serviço de startup
  da API, confere que o schema bate com o modelo e que o `Down` volta até o zero. Os demais testes usam
  `EnsureCreated`, então é esse teste que garante as migrations.

## Escrevendo testes de API

- Use `Infrastructure/ApiTestClient` (`EnviarAsync`, `LerAsync<T>`, `ObterAsync<T>`, `NovaContaPagar`,
  `CriarCompraCartaoAsync`, `CriarContaBancariaAsync`, `CriarContaGerencialAsync`) com os DTOs de
  `ControleFinanceiro.Contracts`, em vez de objetos anônimos e records locais: mudar o contrato quebra a
  compilação dos testes. Os POSTs inline antigos migram para ele quando o arquivo for alterado.
- Asserte o efeito, não só o status: valores, datas, status e ordem do que foi gravado ou listado.
- Recurso de outra família responde 404 (nunca 400/403); `Identidade/TenantIsolationRotasTests` cobre as rotas
  por id, as listagens e as escritas com duas famílias reais. Rota nova com id deve entrar nessa lista.

## Contrato OpenAPI

`Smoke/OpenApiContractTests` compara o Swagger gerado com `contracts/openapi.json`. Mudou o contrato de
propósito? Rode com `CF_UPDATE_OPENAPI=1` para regravar o snapshot e revise o diff junto com o código.

## OCR

Os testes nativos do leitor Bradesco por imagem (`[NativeOcrFact]`) precisam de `python3`, Pillow e
`tesseract-ocr`/`tesseract-ocr-por` no PATH. Fora do CI, quando falta algo disso (ou fora do Linux), eles são
pulados com o motivo na saída (`NativeOcrRuntime.MotivoParaPular`). Com `CI=true` nunca são pulados: o CI instala
o runtime, e a falta dele faz o teste falhar.

## Gate de cobertura

`pwsh scripts/coverage-gate.ps1 -Threshold <linhas> -BranchThreshold <ramos>` roda a solução inteira com o
coletor do coverlet (`coverlet.runsettings`, que só exclui migrations e código gerado), junta os relatórios com o
ReportGenerator e falha se a cobertura de linhas OU a de ramos ficar abaixo do mínimo. É o mesmo passo do CI, e
os valores usados ficam em `.github/workflows/ci.yml`. Eles funcionam como catraca: só sobem. Não reduza os
thresholds nem acrescente exclusões para passar.

## Pacotes vulneráveis

`pwsh scripts/vulnerability-gate.ps1 -MinSeverity High` roda `dotnet list package --vulnerable
--include-transitive` sobre a solução e falha se o comando falhar, se algum projeto não puder ser analisado ou
se houver pacote com severidade High ou maior. É o job `security` do CI. As versões ficam em
`Directory.Packages.props` (Central Package Management, com pinning transitivo).
