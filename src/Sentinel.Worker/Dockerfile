# syntax=docker/dockerfile:1
# Sentinel.Worker image (PL-13). Build from the repo root:
#   docker build -f src/Sentinel.Worker/Dockerfile --build-arg SENTINEL_GIT_SHA=$(git rev-parse --short HEAD) -t sentinel-worker .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
RUN dotnet restore src/Sentinel.Worker/Sentinel.Worker.csproj --locked-mode
RUN dotnet publish src/Sentinel.Worker/Sentinel.Worker.csproj -c Release --no-restore -o /app /p:UseAppHost=false

# aspnet, not runtime: Infrastructure uses the shared ASP.NET Core framework (Identity password hasher).
# Ubuntu, not chiseled (PL-17): the real patch workspace runs git. Still the non-root "app" user (uid 1654).
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
RUN apt-get update     && apt-get install -y --no-install-recommends git ca-certificates     && rm -rf /var/lib/apt/lists/*     && mkdir -p /var/cache/sentinel-repo     && chown app:app /var/cache/sentinel-repo
ARG SENTINEL_GIT_SHA=dev
ENV SENTINEL_GIT_SHA=${SENTINEL_GIT_SHA} DOTNET_ENVIRONMENT=Production     Sentinel__Sandbox__RepoCacheDir=/var/cache/sentinel-repo     Sentinel__Sandbox__WorktreeRoot=/tmp/sentinel-worktrees
WORKDIR /app
COPY --from=build /app ./
# Fixture-backed fakes and the event schema are read at runtime (Sentinel:Adapters:* = Fake).
COPY fixtures/ fixtures/
COPY contracts/ contracts/
USER app
ENTRYPOINT ["dotnet", "Sentinel.Worker.dll"]
