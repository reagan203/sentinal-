# PaymentsApi image (built by .github/workflows/cd.yml with demo/PaymentsApi as the context).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/PaymentsApi.csproj src/packages.lock.json src/
RUN dotnet restore src/PaymentsApi.csproj --locked-mode
COPY version.txt ./
COPY src/ src/
RUN dotnet publish src/PaymentsApi.csproj --no-restore -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
# curl is used by the deploy stacks' healthcheck (deploy/compose.*.yml).
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app ./
USER app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "PaymentsApi.dll"]
