# Imagens fixadas por versão e digest (SEG-32): o build é reproduzível e uma atualização
# da imagem base vira uma mudança revisada. Para atualizar, troque a tag e o digest juntos.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5 AS base
RUN apt-get update && apt-get install -y --no-install-recommends python3 python3-venv python3-pil tesseract-ocr tesseract-ocr-por \
    && rm -rf /var/lib/apt/lists/*
RUN python3 -m venv --system-site-packages /opt/invoice-python && /opt/invoice-python/bin/pip install --no-cache-dir "pypdf[crypto]==6.10.0"
ENV PATH="/opt/invoice-python/bin:${PATH}"
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0.404-noble@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
ARG configuration=Release
WORKDIR /src

COPY ["src/ControleFinanceiro.Api/ControleFinanceiro.Api.csproj", "ControleFinanceiro.Api/"]
COPY ["src/ControleFinanceiro.Application/ControleFinanceiro.Application.csproj", "ControleFinanceiro.Application/"]
COPY ["src/ControleFinanceiro.Domain/ControleFinanceiro.Domain.csproj", "ControleFinanceiro.Domain/"]
COPY ["src/ControleFinanceiro.Infrastructure/ControleFinanceiro.Infrastructure.csproj", "ControleFinanceiro.Infrastructure/"]
COPY ["src/ControleFinanceiro.SharedKernel/ControleFinanceiro.SharedKernel.csproj", "ControleFinanceiro.SharedKernel/"]
COPY ["src/ControleFinanceiro.Contracts/ControleFinanceiro.Contracts.csproj", "ControleFinanceiro.Contracts/"]

COPY Directory.Build.props .
COPY Directory.Packages.props .

RUN dotnet restore "ControleFinanceiro.Api/ControleFinanceiro.Api.csproj"

COPY src/ .

WORKDIR "/src/ControleFinanceiro.Api"
RUN dotnet publish -c $configuration -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .

# O processo que recebe uploads e roda Python/Tesseract sobre PDFs não roda como root (SEG-32).
# A imagem base já traz o usuário "app" (APP_UID); só App_Data e logs precisam ser graváveis. Arquivos
# (anexos, importações, gerados pelo agente) ficam no PostgreSQL (ARQ-02); App_Data só é usado com
# Armazenamento:Provedor=Local.
RUN mkdir -p /app/App_Data /app/logs && chown -R $APP_UID:$APP_UID /app/App_Data /app/logs
USER $APP_UID

ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production

ENTRYPOINT ["dotnet", "ControleFinanceiro.Api.dll"]
