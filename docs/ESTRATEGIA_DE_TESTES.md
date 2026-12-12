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
  de teste. Ex.: `Host=localhost;Port=5432;Database={DB};Username=postgres;Password=...`. Sem a variável, a
  suíte tenta o PostgreSQL de `localhost`.
- `CF_TEST_FORCE_SQLITE=1`: força SQLite em memória. Testes marcados com `[PostgresFact]` são pulados nesse
  modo, e o resultado não substitui a execução em PostgreSQL (o CI roda com PostgreSQL 16).
- As coleções da `Api.Tests` rodam em sequência (CREATE/DROP DATABASE em paralelo gera contenção).

## Contrato OpenAPI

`Smoke/OpenApiContractTests` compara o Swagger gerado com `contracts/openapi.json`. Mudou o contrato de
propósito? Rode com `CF_UPDATE_OPENAPI=1` para regravar o snapshot e revise o diff junto com o código.

## OCR

Os testes nativos do leitor Bradesco por imagem precisam de `python3`, Pillow, `pypdf[crypto]` e
`tesseract-ocr`/`tesseract-ocr-por` no PATH. Sem esse runtime eles falham localmente; o CI instala tudo.

## Gate de cobertura

`pwsh scripts/coverage-gate.ps1 -Threshold 80` roda a solução inteira com o coletor do coverlet
(`coverlet.runsettings`), junta os relatórios com o ReportGenerator e falha abaixo de 80% de linhas. É o mesmo
passo do CI. Não reduza o threshold nem acrescente exclusões para passar.
