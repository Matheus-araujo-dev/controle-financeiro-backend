# AGENTS.md — Backend

.NET 10 + EF Core + PostgreSQL, Clean Architecture. Regra de domínio fica em Domain/Application (nunca em
controller, banco ou frontend). Nomes em português. `TreatWarningsAsErrors` está ligado.

## Comandos

- Build: `dotnet build`
- Testes: `export CF_TEST_POSTGRES="Host=localhost;Port=5432;Database={DB};Username=postgres;Password=<senha>"` e
  `dotnet test tests/<Projeto>` (Domain, Application, Infrastructure, Api). A `Api.Tests` é a mais lenta (~3 min).
- Sem PostgreSQL: `CF_TEST_FORCE_SQLITE=1` (pula `[PostgresFact]`; não substitui o PostgreSQL).
- Gate do CI: `pwsh scripts/coverage-gate.ps1` com os thresholds de linha e ramo que estão no `ci.yml` (catraca:
  não reduza nem acrescente exclusões). Vulnerabilidades: `pwsh scripts/vulnerability-gate.ps1 -MinSeverity High`.
- Versões de pacote só em `Directory.Packages.props`; o `.csproj` cita o pacote sem versão.
- Migration: `dotnet ef migrations add <Nome> -p src/ControleFinanceiro.Infrastructure -s src/ControleFinanceiro.Api`,
  depois `dotnet ef migrations has-pending-model-changes` com os mesmos `-p`/`-s`.
- Testes de OCR nativo precisam de python3, Pillow e tesseract (com `por`) no PATH; sem isso são pulados com
  motivo fora do CI. No CI (`CI=true`) são obrigatórios.

## Armadilhas

1. **Filtro de tenant**: entidades `ITenantEntity` só aparecem com workspace corrente definido (`FamiliaId`), e
   gravar entidade de tenant sem workspace ou de outro workspace lança erro. Jobs e webhooks precisam definir o
   workspace (`DefinirWorkspaceCorrente`) antes de consultar ou gravar. `IgnoreQueryFilters` só com justificativa.
2. **Registrar configuration**: serviço novo precisa entrar no DI (`AddInfrastructure`/extensões da Application)
   e entidade nova precisa de `IEntityTypeConfiguration` e `DbSet`; sem isso o teste de API falha em runtime.
3. **Snapshot OpenAPI**: mudar request/response/rota quebra `OpenApiContractTests`. Se a mudança for intencional,
   rode com `CF_UPDATE_OPENAPI=1` e versione `contracts/openapi.json` (o frontend gera tipos dele).
4. **Fuso**: datas de negócio são `DateOnly`/datas locais do Brasil; use `IClock`, não `DateTime.Now`, e
   gravações em UTC (`*EmUtc`).
5. **Migrations aditivas**: não apague nem reescreva dados de cadastro (pessoas, contas, cartões, categorias,
   famílias, usuários); não conte com `Down` em produção. Conflito no snapshot: `migrations remove`, merge e
   gere de novo.

## Mais

`README.md` (como rodar e deploy), `docs/ESTRATEGIA_DE_TESTES.md`, `docs/CODE_REVIEW.md` (achados e status).
