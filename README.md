# Backend - Controle Financeiro

API do controle financeiro familiar: cadastros, contas a pagar/receber, cartões e faturas, conciliação,
dashboard, agente de IA (chat, WhatsApp e MCP) e importações.

## Stack

| Categoria | Tecnologia |
|-----------|------------|
| Plataforma | .NET 10 / ASP.NET Core |
| ORM e banco | EF Core 10 + PostgreSQL (Npgsql) |
| Arquitetura | Clean Architecture (Api, Application, Domain, Infrastructure, Contracts, SharedKernel) |
| API | OpenAPI/Swagger, contrato versionado em `contracts/openapi.json` |
| Testes | xUnit + FluentAssertions, coverlet + ReportGenerator |
| Leitura de faturas | Python 3 + Pillow + `pypdf[crypto]` e Tesseract (`por`) |
| Deploy | Docker no Railway |

## Estrutura

```
src/
├── ControleFinanceiro.Api/            # Controllers, autenticação, filtros, workers, MCP
├── ControleFinanceiro.Application/    # Serviços de aplicação e regras de uso
├── ControleFinanceiro.Contracts/      # DTOs de request/response
├── ControleFinanceiro.Domain/         # Entidades e regras de domínio
├── ControleFinanceiro.Infrastructure/ # EF Core, migrations, provedores externos, leitores de PDF
└── ControleFinanceiro.SharedKernel/   # Abstrações compartilhadas
tests/                                 # Domain, Application, Infrastructure e Api
docs/                                  # Regras por tema e o code review
```

## Rodar localmente

Pré-requisitos: SDK .NET 10 e PostgreSQL. Para importar faturas em PDF/imagem, também `python3`, `python3-pil`,
`pypdf[crypto]==6.10.0`, `tesseract-ocr` e `tesseract-ocr-por` no PATH.

```bash
dotnet restore
dotnet run --project src/ControleFinanceiro.Api
```

- `appsettings.Development.json` (versionado) aponta para
  `Host=localhost;Port=5432;Database=ControleFinanceiro;Username=postgres;Password=postgres` e libera as
  origens do Vite. Ajustes da sua máquina vão em `appsettings.Local.json` (ignorado pelo git) ou em variáveis
  de ambiente.
- As migrations são aplicadas na subida da API.
- URLs (perfil `http`): API em `http://localhost:5000`, Swagger UI em `http://localhost:5000/swagger`
  (só em Development/Testing) e health em `/health`, `/health/live` e `/health/ready`.

### Autenticação (`Auth:Mode`)

- `SelfJwt` (padrão e produção): login Google (`POST /api/v1/auth/google`), JWT próprio assinado com
  `Auth:JwtSigningKey` e refresh token em cookie HttpOnly.
- `Development`: usuário fixo pelo header `Auth:DevelopmentUserHeader`; proibido fora de Development/Testing.
- `JwtBearer`: provedor externo (`Auth:Authority`/`Auth:Audience`).
- Agentes externos usam API key (`X-Api-Key` ou `Authorization: Bearer cfk_...`).

## Testes

```bash
export CF_TEST_POSTGRES="Host=localhost;Port=5432;Database={DB};Username=postgres;Password=<senha>"
dotnet test
```

- `CF_TEST_POSTGRES`: PostgreSQL dos testes; `{DB}` vira um banco criado e apagado por fábrica.
- `CF_TEST_FORCE_SQLITE=1`: roda em SQLite em memória e pula os testes `[PostgresFact]` (proibido no CI, onde o
  PostgreSQL é obrigatório).
- `CF_UPDATE_OPENAPI=1`: regrava `contracts/openapi.json` quando o contrato mudou de propósito; revise o diff.
- Gate de cobertura (o mesmo do CI, linhas e ramos): `pwsh scripts/coverage-gate.ps1`, com os thresholds do
  `.github/workflows/ci.yml`.
- Pacotes vulneráveis (o mesmo do CI): `pwsh scripts/vulnerability-gate.ps1 -MinSeverity High`.

Detalhes em `docs/ESTRATEGIA_DE_TESTES.md`.

## Migrations

```bash
dotnet tool install --global dotnet-ef
dotnet ef migrations add <Nome> -p src/ControleFinanceiro.Infrastructure -s src/ControleFinanceiro.Api
dotnet ef migrations has-pending-model-changes -p src/ControleFinanceiro.Infrastructure -s src/ControleFinanceiro.Api
```

Migrations são aditivas: não apagam dados de cadastro nem têm `Down` executado em produção.

## CI e deploy

- `.github/workflows/ci.yml`: build, testes com PostgreSQL 16 e runtime de OCR, gate de cobertura (80% de
  linhas), publicação do contrato OpenAPI como artefato e checagem de pacotes vulneráveis.
- Railway constrói o `Dockerfile` e só publica depois do CI verde. Healthcheck: `/health/live`.
- Em produção, configure ao menos: `DATABASE_URL` ou `ConnectionStrings__DefaultConnection`,
  `Auth__JwtSigningKey`, `Cors__AllowedOrigins__0` (a API não sobe sem origem de CORS fora de
  Development/Testing), `Whatsapp__WebhookSecret` e, se houver família padrão,
  `Identidade__FamiliaPadraoEmailDono`.

## Documentação

- `docs/AGENTE_IA_E_MCP.md` — agente de IA e servidor MCP.
- `docs/IMPORTACAO_E_CONCILIACAO_DE_FATURAS.md`, `docs/DASHBOARD_E_FATURAS.md`, `docs/RECORRENCIA.md` — regras
  de negócio por tema.
- `docs/SEGURANCA_ISOLAMENTO_E_SESSAO.md` — isolamento entre famílias e sessão.
- `docs/CODE_REVIEW.md` — achados do code review e o status de cada um.
- `docs/archive/` — registros históricos, sem garantia de estarem atuais.
