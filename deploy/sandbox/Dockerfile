# syntax=docker/dockerfile:1
# Sentinel sandbox image (PL-17, deep-end S1/S2). Built ONLY by scripts/build-sandbox-image.ps1 (or .sh), never by the
# worker. The build context is prepared by that script:
#   restore/   the restore inputs of the service's folder (*.sln, *.slnx, *.csproj, Directory.*.props, global.json,
#              packages.lock.json): no source code
#   sandbox/   NuGet.Config (local folder source only) and run-tests.sh
# Packages are restored here, at image build. That is the only time the sandbox ever has network.
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff
FROM ${SDK_IMAGE}

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1 \
    DOTNET_CLI_USE_MSBUILD_SERVER=0 \
    DOTNET_GENERATE_ASPNET_CERTIFICATE=false \
    NUGET_PACKAGES=/nuget \
    HOME=/tmp

COPY restore/ /restore/
RUN set -eu; \
    cd /restore; \
    for sln in $(find . -maxdepth 1 \( -name '*.sln' -o -name '*.slnx' \)); do \
      dotnet restore "$sln" --locked-mode -p:NuGetAudit=false; \
    done; \
    cd /; rm -rf /restore /tmp/* /tmp/.[!.]*; \
    chmod -R a-w /nuget; \
    mkdir -p /work /sandbox && chown 10001:10001 /work && chmod 0755 /sandbox

COPY --chmod=0444 sandbox/NuGet.Config /sandbox/NuGet.Config
COPY --chmod=0555 sandbox/run-tests.sh /sandbox/run-tests.sh

# Non-root. The runner also forces User=10001, a read-only root fs, no capabilities and an internal network.
USER 10001:10001
WORKDIR /work
CMD ["/sandbox/run-tests.sh"]
