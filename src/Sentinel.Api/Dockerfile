# syntax=docker/dockerfile:1
# Sentinel.Api image (PL-13). Build from the repo root:
#   docker build -f src/Sentinel.Api/Dockerfile --build-arg SENTINEL_GIT_SHA=$(git rev-parse --short HEAD) -t sentinel-api .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet restore src/Sentinel.Api/Sentinel.Api.csproj --locked-mode
RUN dotnet publish src/Sentinel.Api/Sentinel.Api.csproj -c Release --no-restore -o /app /p:UseAppHost=false

# Chiseled: no shell, no package manager, runs as the non-root "app" user (uid 1654).
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS runtime
ARG SENTINEL_GIT_SHA=dev
ENV SENTINEL_GIT_SHA=${SENTINEL_GIT_SHA} DOTNET_ENVIRONMENT=Production ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_HTTP_PORTS=8080
WORKDIR /app
COPY --from=build /app ./
# Fixture-backed fakes and the event schema are read at runtime (Sentinel:Adapters:* = Fake).
COPY fixtures/ fixtures/
COPY contracts/ contracts/
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "Sentinel.Api.dll"]
