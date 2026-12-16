# Sandbox runner and patch workspace (PL-17)

The sandbox lets Sentinel claim "the fix was proven" and mean it. Before a PR is opened, the generated patch is
applied to the newest commit of the service's repository, built, and tested against a real Postgres. The pull request
starts from that same commit. All of that runs in
a container that cannot reach the internet, cannot write outside its own work volume and cannot outlive 180 s. Those limits can be set lower, never higher.

| Piece | Where | Adapter switch |
|---|---|---|
| `GitPatchWorkspace` (real `IPatchWorkspace`) | `src/Sentinel.Infrastructure/Sandbox/GitPatchWorkspace.cs` | `Sentinel:Adapters:Workspace = Real` |
| `DockerSandboxRunner` (real `ISandboxRunner`) | `src/Sentinel.Infrastructure/Sandbox/DockerSandboxRunner.cs` | `Sentinel:Adapters:Sandbox = Real` |
| `DiffPolicy` (which files a patch may touch) | `src/Sentinel.Infrastructure/Sandbox/DiffPolicy.cs` | always on in the real workspace |
| `SandboxJanitor` (startup cleanup in the worker) | `src/Sentinel.Infrastructure/Sandbox/SandboxJanitor.cs` | registered when Sandbox = Real |
| Sandbox image | `deploy/sandbox/` built by `scripts/build-sandbox-image.ps1` (or `.sh`) | per service: Services > Fix settings ([add-a-service.md](add-a-service.md)) |

## Threat model

**Building untrusted code is running untrusted code (deep-end S2).** The patch comes from an LLM that read
attacker-influenced telemetry. MSBuild targets, source generators, analyzers, test code and module initialisers all
execute during `dotnet build` and `dotnet test`. So the question is not "is the patch safe?" but "what can code in
this container do?". The answer has to be: nothing that matters.

| Threat | Control |
|---|---|
| Exfiltrate secrets or source over the network | Per-run Docker network with `Internal = true`: no route out, no DNS beyond the run's own containers (S3). A probe test checks this on every fixture run. |
| Pull a malicious package at build time | Packages are restored **once, at image build** (S1). The run restores with `--locked-mode` from `/nuget` only (`deploy/sandbox/NuGet.Config`), and `/nuget` is read-only. The diff policy also rejects any change to `*.csproj`, `*.props`, `*.targets`, `packages.lock.json`, `NuGet.Config` and `global.json`. |
| Escape to the host through Docker | The sandbox has **no Docker socket** and no bind mounts. Only the worker holds the socket (S4), and every flag is a constant in `DockerSandboxRunner`. The image name comes from the service's settings, which only an Approver can change, and must be a local `sentinel-sandbox-*` name: no registry, no path. The LLM sees and sets neither. |
| Escalate inside the container | User `10001:10001`, `CapDrop: ALL`, `no-new-privileges`, not privileged, read-only root filesystem. |
| Exhaust the host | 1 GB memory with no swap, 2 CPUs, 512 pids, 512 MB `/tmp`, 180 s wall clock, then kill. |
| Leave things behind | `finally` removes both containers, the volume and the network, even on cancellation. The worker's startup janitor removes anything labelled `sentinel.sandbox=true` older than 10 minutes. |
| Change the pipeline, deploy scripts or other services | The diff policy allows only the folders set for the service (for payments-api `demo/PaymentsApi/src/**` and `demo/PaymentsApi/tests/**`); with none set, nothing. It also rejects symlinks, submodules, binary patches, hidden paths, `..` and paths outside those folders. Rejected diffs never start a container. |
| Leak secrets in logs | Logs are capped at 1 MB and passed through `ISecretRedactor` before they are stored or shown. |

## One run, step by step

```text
worker (holds docker.sock)
 │ 1 GitPatchWorkspace: git fetch (bare mirror) → git worktree add <baseSha> → DiffPolicy → git apply --check → git apply
 │ 2 docker network create sbx-<run> --internal
 │ 3 only with a test database name: postgres:16-alpine  alias "db", tmpfs data dir, random password, healthcheck pg_isready -h 127.0.0.1
 │ 4 docker volume create sbx-<run>-work
 │ 5 create (not start) sbx-<run> from the sandbox image with the fixed flags below
 │ 6 PUT /containers/sbx-<run>/archive  ← tar of the service's code folder (owner 10001, no bin/obj/.git)
 │ 7 start; wait ≤ timeout (default 180 s); on timeout: kill → Inconclusive "timeout after 180 s"
 │ 8 logs (≤ 1 MB, redacted) + GET /containers/sbx-<run>/archive?path=/work/TestResults → parse *.trx
 └ 9 finally: rm -f both containers, rm volume, rm network; dispose the worktree
```

Inside the container, `/sandbox/run-tests.sh` (baked into the image) does an offline `dotnet restore --locked-mode`,
then `dotnet build --no-restore -c Release` and `dotnet test --no-build --logger trx`. If the `global.json` in the code folder
selects Microsoft.Testing.Platform, it uses `--report-trx` instead.

### Verdict

| Situation | Outcome |
|---|---|
| Exit 0, tests ran, none failed | `Passed` |
| Any failed test in the TRX files | `Failed`. `FailedTests` holds the fully qualified names, and the logs end with `FAILED <name>: <first error line>`. |
| Non-zero exit and no TRX | `Failed` ("build failed" when the log has `error CS…`/`MSB…`/`NU…`) |
| Patch rejected by the policy, or it does not apply | `Failed`, logs start with `sandbox: patch rejected: …` or `sandbox: The diff does not apply …`. No container is started. |
| Timeout | `Inconclusive`, "timeout after N s" |
| OOM kill, Docker errors, database never ready | `Inconclusive`, "infrastructure error: …" |

Failing tests are a result, never an exception (CT-06). Only cancellation of the caller's token throws.

## Every Docker flag, and why

| Flag (`DockerSandboxRunner`) | Value | Why |
|---|---|---|
| `Image` | The service's sandbox image, must be a local `sentinel-sandbox-*` name | Checked when it is saved and again before each run (S4) |
| `User` | `10001:10001` | Non-root; owns `/work` in the image |
| `NetworkMode` | `sbx-<run>` (internal) | Database reachable, internet not (S3). `--network none` would also cut off the database. |
| `ReadonlyRootfs` | `true` | Nothing outside `/work` and `/tmp` is writable |
| `Tmpfs` | `/tmp: rw,size=512m` | `HOME=/tmp`: the SDK's first-run files and NuGet scratch |
| `Mounts` | named volume `sbx-<run>-work` at `/work` | Fresh per run; no host paths |
| `Memory` / `MemorySwap` | 1 GB / 1 GB (`MemoryMb`) | No swap: an over-limit run is OOM-killed, which counts as Inconclusive |
| `NanoCPUs` | 2 000 000 000 (`Cpus`) | 2 CPUs |
| `PidsLimit` | 512 | Stops fork bombs |
| `CapDrop` | `ALL` | No capabilities |
| `SecurityOpt` | `no-new-privileges` | setuid binaries cannot raise privileges |
| `Privileged` | `false` | Explicit |
| Labels | `sentinel.sandbox=true`, `sentinel.run=<run>` | For cleanup, the janitor and tests |
| `Cmd` | `/sandbox/run-tests.sh` | Fixed script, read-only, from the image |

## The offline restore trick (S1)

`scripts/build-sandbox-image.ps1` copies **only** the restore inputs of the code folder (`-Source`, default `demo/PaymentsApi`) into a temporary build
context: `*.sln`, `*.slnx`, `*.csproj`, `Directory.Build.props`, `Directory.Packages.props`, `global.json` and
`packages.lock.json`. No source code goes in. The Dockerfile runs `dotnet restore --locked-mode` with
`NUGET_PACKAGES=/nuget`, then `chmod -R a-w /nuget`. At run time the same restore runs against
`/sandbox/NuGet.Config`, whose only source is `/nuget`. Every package is already there, so no network is needed,
and a lock file mismatch fails the run instead of downloading anything.

The image tag is a hash of those inputs plus the Dockerfile, `NuGet.Config` and `run-tests.sh`. The `.ps1` and `.sh`
scripts compute the same hash. The image is also tagged `sentinel-sandbox-payments:current`, which is what
the seeded payments-api uses, and the hashed tag is written to `deploy/sandbox/current-tag.txt`.

**When to rebuild:** whenever a PaymentsApi package, lock file or SDK version changes.

```powershell
.\scripts\build-sandbox-image.ps1
```

The worker never builds images. A run with a lock file the image does not match fails with a NuGet error in the logs.

## The sibling-container trap

The worker runs in a container and talks to the host's Docker daemon through the socket. If it bind-mounted
`/tmp/sentinel-worktrees/ws-…` into the sandbox, Docker would look for that path **on the host**, where it does not
exist. That is the classic "Docker-outside-of-Docker" bug. So nothing is bind-mounted. The worktree is streamed into
the created container as a tar (`PUT /containers/{id}/archive`, which works into a volume even with a read-only root
filesystem), and the results come back the same way (`GET /containers/{id}/archive`).

## Configuration (`Sentinel:Sandbox`)

| Key | Default | Notes |
|---|---|---|
| `DockerEndpoint` | empty: resolved like the docker CLI (`DOCKER_HOST`, then the current context) | e.g. `unix:///var/run/docker.sock` |
| `DatabaseImage` | `postgres:16-alpine` | |
| `DatabaseReadyTimeout` | `00:00:45` | |
| `MemoryMb` | `1024` | 256 to 1024. The design rule's 1 GB is the maximum: a higher value stops the worker at start |
| `Cpus` | `2` | 0.5 to 2 |
| `RunTimeout` | `00:03:00` | 10 s to 180 s. A longer timeout in a request is cut to this |
| `RepositoryUrl` | empty | Clone URL of the configured repository (`SENTINEL_GITHUB_REPOSITORY`) only; a local path works for tests |
| `CloneBaseUrl` | `https://github.com` | Every other connected repository is cloned from `{CloneBaseUrl}/{owner}/{name}.git` |
| `RepoCacheDir` | `%TEMP%/sentinel-repo-cache`; `/var/cache/sentinel-repo` in the worker image (named volume in compose) | Bare mirror, fetched before each run |
| `WorktreeRoot` | `%TEMP%/sentinel-worktrees` | One worktree per run, removed on dispose |
| `JanitorMaxAge` | `00:10:00` | |

**Git authentication.** `IGitAccessTokenSource` supplies the token. It is anonymous until PL-11 registers the GitHub
App installation token. The token reaches git through `GIT_CONFIG_COUNT/KEY/VALUE` environment variables as an
`http.extraHeader`, so it never appears on a command line.

**In compose** (`deploy/compose.sentinel.yml`):
- Set `SANDBOX_ADAPTER=Real` and `SENTINEL_REPO_URL` in `.env`.
- On a small machine, lower `SANDBOX_MEMORY_MB`, `SANDBOX_CPUS` or `SANDBOX_TIMEOUT`.
- The worker joins group `DOCKER_GID` (default `0`, which is right for Docker Desktop's socket, `root:root 0660`) so
  the non-root `app` user can use the socket.
- The worker image is now `aspnet:10.0` (Ubuntu, with git) instead of chiseled, because the workspace runs git.

## Tests

| Id | Test | Needs |
|---|---|---|
| CT-06 (real) | `tests/Sentinel.ContractTests/Contracts/DockerSandboxRunnerContractTests.cs` | Docker |
| PL-T30 | `DockerSandboxRunnerTests.Run_KnownGoodFix_PassedWithCountsAndLogs` (+ timeout → Inconclusive, worktree apply/dispose) | Docker, git |
| PL-T31 | `Run_WrongFix_FailedWithRegressionTestName`, `Run_PatchTouchesProjectFile_…` (+ `DiffPolicyTests`, `TrxParserTests`, workspace rejections) | Docker, git (unit tests: none) |
| PL-T32 | `Run_DuringRun_LockedDownOfflineAndCleanedUp`: inspects the live container (1 GB, 2e9 NanoCPUs, read-only, user 10001, no socket, internal network), passes only if the no-internet probe test passes, and checks that no container, volume or network with `sentinel.run=<id>` is left | Docker |

The Docker tests skip with a clear message when Docker is unreachable. They build `sentinel-sandbox-fixture:test`
from `tests/fixtures/sandbox-payments` (a buildable stand-in for Dev 3's PaymentsApi around the golden fixture's
v1.4.2 source; see its README) and create a throwaway git repository for the workspace.

```powershell
dotnet test --project tests\Sentinel.IntegrationTests --filter-namespace Sentinel.IntegrationTests.Sandbox
dotnet test --project tests\Sentinel.ContractTests --filter-class "*DockerSandboxRunnerContractTests"
docker ps -a --filter "label=sentinel.sandbox=true"     # empty afterwards
docker network ls --filter "name=sbx-"                    # empty afterwards
```

Measured on the dev machine: one run takes about 10 to 15 s (budget 180 s, target under 90 s). The whole sandbox
suite takes about 1 minute.

## After the hackathon

Containers share the host kernel, so a kernel exploit escapes. Stronger options, roughly in order of effort:

1. **gVisor** (`--runtime=runsc`): a user-space kernel in front of the container; it is one flag in
   `DockerSandboxRunner` once the runtime is installed.
2. **Kata Containers or Firecracker microVMs**: each run gets its own kernel.
3. **A disposable VM per run** (e.g. ephemeral CI runners), with the worker never holding the Docker socket at all.

It would also help to move the Docker socket out of the worker behind a tiny "sandbox broker" service that accepts
only "run this tar with the fixed profile", so a compromised worker cannot start arbitrary containers.
