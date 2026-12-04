# Sentinel: Dev 1 Platform & DevOps Playbook

Dec 4, 2026 · @REAGAN

This playbook takes you, Dev 1 (Platform & DevOps lead), from an empty repo to a demo-ready platform in 48 hours. It gives you one copy-paste Claude Code prompt per task, in the order you build them, with the SRS references, deep-end fixes, tests and PowerShell checks for each.

## How to use this playbook

1. Do **Step 0** once, before H0 if you can. It installs your tools, creates the repo, and writes `CLAUDE.md`, the file Claude Code reads at the start of every session. Every later prompt relies on it.
2. For each task, create the branch shown, paste the prompt into Claude Code (opened in `C:\Users\reagan\projects\personal\sentinal`), let it work, then run the **Verify** commands yourself. Do not merge until the Definition of done is fully ticked.
3. Open one PR per task, titled with the task id (`PL-07: OTLP log and span ingest`). Squash-merge behind green CI.
4. At each checkpoint (C0..C5), use the checkpoint section at the end to confirm what you hand to Dev 2 and Dev 3.

**Reading the prompts.** Each prompt block is self-contained. The text under it ("Why this matters", "Verify", "Done when") is for you, not for Claude Code. If a prompt is too big for one session, tell Claude Code: "Do part 1 (files and code) now, then stop. I will ask for tests next."

**No AI attribution.** Step 0 configures Claude Code so commits and PRs carry no co-author trailer or "Generated with" footer, and `CLAUDE.md` repeats the rule. Check `git log -1` after the first commit to confirm.

## Your role in one paragraph

You own the plumbing that makes Sentinel real: `Sentinel.Api`, `Sentinel.Infrastructure`, `Sentinel.Worker`, every workflow under `.github/workflows` except `frontend-ci.yml`, and `deploy/`. Dev 2's orchestrator and agents never touch a database, GitHub, Docker or Prometheus directly; they call your interfaces. Day 1 you replace the fakes with real adapters (database, telemetry, real-time hub, read API, auth, GitHub reading). Day 2 you make the fix travel: CI, staging, the Sentinel gate, the production approval, rollback and the locked-down sandbox.

## Scope legend

| Tag | Meaning | Rule |
| --- | --- | --- |
| **\[SRS\]** | Required by the SRS v1.0 | Must ship |
| **\[DEEP\]** | A fix from the deep-end docs (T1, S5, O4...) that changes how an SRS task is built | Must ship, inside the task it belongs to |
| **\[EXT\]** | Expanded scope I added for you, beyond the SRS | Do only if the task's SRS work is done and you are on time. Each one says how long it takes and when to cut it |

The SRS numbers Dev 1 tasks PL-01 and PL-03 to PL-20; there is no PL-02. This playbook uses that free slot for **PL-02 \[EXT\] Developer experience and self-observability** (scripts, health checks, seed, dashboards), built in small slices alongside other tasks.

## Your 48 hours at a glance

| When | Task | Builds against | Done when |
| --- | --- | --- | --- |
| Before H0 | Step 0: tools, SSH, repo, CLAUDE.md | Nothing | `dotnet build` and `docker compose` work; first commit pushed |
| H0–H4 | J-01..J-06 joint (you lead J-01, J-05, J-06) | Nothing | **C0**: contracts frozen, fakes pass, compose up on 3 laptops |
| H4–H5 | PL-01 Backend CI | J-01 | PR CI under 4 min, blocks merge |
| H5–H8 | PL-03 EF Core schema, 20 tables | Contracts | Migrations up/down; evidence immutable |
| H8–H9 | PL-04 EF IIncidentStore | CT-08, CT-09 | Contract tests pass; xmin concurrency |
| H9–H12 | PL-07 Telemetry pipeline | Fixture OTLP | Logs/spans in Postgres < 5 s. **C1** at H12 |
| H12–H14 | PL-09 SignalR hub + publisher | ScriptedOrchestrator | Grouped broadcast; gap-free sequence |
| H14–H16 | PL-05 Read API | ScriptedOrchestrator | CT-14 green; problem+json |
| H16–H17 | PL-06 Auth | Nothing | Roles enforced on every write |
| H17–H19 | PL-08 Real ITelemetryQuery | CT-01..03 | Contract tests against real Prometheus + Postgres |
| H19–H20 | PL-10 Worker host | ScriptedOrchestrator | Resumes after kill -9. **C2** at H20 |
| H20–H22 | PL-11 GitHub App + IRepositoryReader | CT-04, CT-05 | Passes against the demo repo |
| H22–H26 | Rest | — | Handover note written first |
| H26–H28 | PL-13 Staging + prod stacks, runner | PaymentsApi image | Both stacks healthy |
| H28–H31 | PL-12 ci.yml, cd.yml, rollback.yml | Fake gate | PR → staging → gate → approval → prod |
| H31–H34 | PL-17 Real sandbox | CT-06 | Locked down, limits enforced |
| H34–H36 | PL-14 Real IPipelineGateway | CT-07 | Idempotent PR + dispatch |
| H36–H37 | PL-15 Webhook receiver | Recorded payloads | 401 on bad HMAC; dedup |
| H37–H38 | PL-16 Deployments API + gate | AlwaysPassVerifier | Gate script exits 0/1 by verdict |
| H38–H39 | PL-18 Write endpoints | ScriptedOrchestrator | 409 guards. |
| H39–H42 | PL-19 Hardening | Real stack | PL-T38..T42 green. **C3** at H40 |
| H42–H46 | PL-20 Demo infrastructure | Real stack | Reset < 90 s, 3 times. **C4** H43, **C5** H46 |

## Plan changes from the deep-end docs you must adopt

These are defects in the SRS as written. Each is built into the prompt it affects.

| Id | Change | Where it lands |
| --- | --- | --- |
| T1 | Prometheus scrapes every 5 s; PaymentsApi exports metrics every 5 s (Dev 3 sets the app side) | J-06, PL-07 |
| T2 | Collector exporter sets `resource_to_telemetry_conversion: enabled`, so `service_name` and `deployment_environment` are real labels | J-06, PL-07, PL-08 |
| T3 | Request-duration buckets extended to 60 s (app side); your PromQL treats a p95 equal to the top bucket as "at least" | PL-08 |
| T4 | Fixtures and log search use Npgsql's real message: "The connection pool has been exhausted" | J-04, PL-08 |
| T6 | `absent_over_time` query exposed so Dev 2 can add an "absent traffic" rule | PL-08 |
| T8 | The gate job runs 60 s of synthetic k6 load on staging before polling the verdict | PL-12 |
| T9 | W3C `traceparent` stored on each job row | PL-10 |
| O1 | PR creation and workflow dispatch are idempotent (look up by branch; idempotency key input) | PL-14 |
| O2 | Lease row carries a fencing token; long steps renew the lease | PL-10 |
| O3 | Gap-free sequence via `Incidents.LastSequence` + `UPDATE ... RETURNING`, never a Postgres SEQUENCE | PL-03, PL-09 |
| O4 | Timers are jobs with `NotBefore`; never `Task.Delay` for minutes | PL-10 |
| O6 | Webhooks: verify HMAC on raw body, store, return 202, process async, statuses monotonic | PL-15 |
| O7 | Tunnel for webhooks in dev and demo, plus a 5 s polling fallback | PL-14, PL-15 |
| S1 | Sandbox image pre-restores packages; tests run with `--no-restore`; patches that touch package references are rejected | PL-17 |
| S3 | Per-run internal Docker network with a throwaway Postgres; no internet egress | PL-17 |
| S4 | Docker socket only in the worker; fixed image and flags in code | PL-17 |
| S5 | Required reviewers need a public repo (or Enterprise) | Step 0, PL-12 |
| S6 | Fork PRs never run on the self-hosted runner | PL-13, PL-12 |
| S7 | One concurrency group per environment, no cancel-in-progress | PL-12 |
| S8 | 60 s post-deploy window; NFR-P5 and PL-T42 become ≤ 4 min | PL-12, PL-19 |
| R1 | Hub supports re-`JoinIncident` after reconnect; timeline `?afterSequence` fills gaps | PL-09, PL-05 |
| R2 | Events carry ids and short summaries; details over REST | PL-09 |
| R3 | Telemetry pruning by TRUNCATE on reset, small batched deletes otherwise | PL-10, PL-20 |
| R4 | Migrations run once, by a dedicated migrator, never in both API and worker | PL-03, PL-13 |

## Decided: the production approval gate (repo goes public)

GitHub only enforces Environment required reviewers on **public** repositories on Free, Pro and Team plans; private repos need Enterprise ([GitHub docs](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments)). Branch protection on a private repo also needs a paid plan. Without one of these, FR-17's safety gate silently does not exist.

**Recommendation: make `reagan203/sentinal-` public**, and protect the self-hosted runner as described in PL-13 (S6). It costs nothing, keeps the gate exactly as the SRS describes it, and lets judges read the code. The alternatives are an Enterprise trial org, or a Sentinel-side gate (the prod job polls a Sentinel "production approved" endpoint), which adds about 2 hours of work to PL-16 and PL-18 and is weaker in the demo story. **Decision (4 Dec 2026): the repo goes public.** Make it public in Step 0.7, apply the S6 runner protections in PL-13, and verify the reviewer prompt appears in the GitHub UI before H24.

## Step 0: set up from zero on Windows

Step 0 takes about 60–90 minutes and ends with your first commit on GitHub and Claude Code configured for the repo. Do it before H0 so the team starts on J-01 immediately. Run everything in **PowerShell** unless a step says otherwise.

### 0.1 Install the toolchain

Open PowerShell **as Administrator** once and install everything the SRS lists for the team (section 4, "Shared tooling").

```powershell
# Core tools
winget install --id Git.Git -e
winget install --id GitHub.cli -e
winget install --id Microsoft.DotNet.SDK.10 -e
winget install --id Docker.DockerDesktop -e
winget install --id CoreyButler.NVMforWindows -e   # Node version manager, so you can pin Node 22 as the SRS asks
winget install --id Microsoft.VisualStudioCode -e
winget install --id Bruno.Bruno -e                 # HTTP client for trying the API
winget search k6                                     # then install the Grafana k6 id it shows

# WSL2 + Ubuntu: Docker Desktop's engine and, later, the self-hosted Actions runner (PL-13)
wsl --install -d Ubuntu-24.04

# Windows long paths (node_modules and nested .NET paths break without it)
New-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem" -Name LongPathsEnabled -Value 1 -PropertyType DWORD -Force
```

Close and reopen PowerShell (normal, not admin), then:

```powershell
nvm install 22
nvm use 22
npm install -g @anthropic-ai/claude-code   # skip if Claude Code is already installed
dotnet tool install --global dotnet-ef

# Check every version. All must print without errors.
git --version; gh --version; dotnet --list-sdks; node -v; npm -v; docker version; docker compose version; dotnet ef --version; k6 version
```

**Docker Desktop settings:** Settings → General → "Use the WSL 2 based engine" on. Settings → Resources → WSL integration → enable for Ubuntu-24.04. Give Docker at least 8 GB memory (`%UserProfile%\.wslconfig` with `[wsl2]` and `memory=10GB` if your machine has 16 GB+). The stack you will run holds Postgres, Prometheus, the Collector, two PaymentsApi stacks, Sentinel and sandbox containers at once.

**Why this matters.** NFR-P8 says `docker compose up` on a clean machine must work in under 10 minutes. You are the person who proves it, so your own machine must be set up exactly as the README will tell the others.

### 0.2 Git identity and line endings

```powershell
git config --global user.name  "<Your Name>"            # the name your commits are signed with
git config --global user.email "<your GitHub email>"
git config --global init.defaultBranch main
git config --global core.autocrlf false                 # .gitattributes decides line endings instead
git config --global core.longpaths true
git config --global pull.rebase true
```

**Why `autocrlf false`:** shell scripts (`sentinel-gate.sh`, `reset.sh`) run inside Linux containers and on the WSL runner. A Windows CRLF line ending makes them fail with `/bin/bash^M: bad interpreter`. The repo's `.gitattributes` (written below) forces LF for everything except `.ps1`, `.cmd` and `.sln` files.

### 0.3 SSH key check and GitHub access

Your remote is SSH (`git@github.com:reagan203/sentinal-.git`), so Git needs a key GitHub trusts.

```powershell
# 1. Do you already have a key?
Test-Path $HOME\.ssh\id_ed25519.pub

# 2. If False, create one (press Enter for the default path; set a passphrase)
ssh-keygen -t ed25519 -C "<your GitHub email>"

# 3. Run the Windows ssh-agent so you type the passphrase once per boot
Get-Service ssh-agent | Set-Service -StartupType Automatic
Start-Service ssh-agent
ssh-add $HOME\.ssh\id_ed25519

# 4. Make Git use Windows OpenSSH (the one the agent serves), not Git's bundled ssh
git config --global core.sshCommand "C:/Windows/System32/OpenSSH/ssh.exe"

# 5. Log in to the GitHub CLI and upload the key (skip upload if GitHub already has it)
gh auth login --git-protocol ssh --web
gh ssh-key add $HOME\.ssh\id_ed25519.pub --title "sentinel-laptop"

# 6. Test. Expected: "Hi reagan203! You've successfully authenticated..."
ssh -T git@github.com
```

### 0.4 Initialise the local repo and connect the remote

The folder exists and the GitHub repo is empty, so you initialise locally and push.

```powershell
cd C:\Users\reagan\projects\personal\sentinal
Get-ChildItem -Force          # confirm it is empty, or only holds files you want committed
git init -b main
git remote add origin git@github.com:reagan203/sentinal-.git
git remote -v
```

**Optional rename.** The repo is named `sentinal-` (spelling plus a trailing hyphen). If you want `sentinel`, rename it now in GitHub → Settings → General, then run `git remote set-url origin git@github.com:reagan203/sentinel.git`. GitHub redirects the old URL, but GHCR image names and the GitHub App installation are easier to read with the clean name. Everything below writes `<owner>/<repo>` so it works either way.

### 0.5 Configure Claude Code for this repo (no AI attribution)

Create `.claude\settings.json` in the repo root. `attribution` with empty strings removes the co-author trailer and the PR footer; `includeCoAuthoredBy` is the older name of the same switch, kept for older Claude Code versions. The permissions list lets Claude Code run the build and test commands without asking each time.

```json
{
  "attribution": { "commit": "", "pr": "" },
  "includeCoAuthoredBy": false,
  "permissions": {
    "allow": [
      "Bash(dotnet build:*)", "Bash(dotnet test:*)", "Bash(dotnet restore:*)", "Bash(dotnet ef:*)",
      "Bash(dotnet new:*)", "Bash(dotnet sln:*)", "Bash(dotnet add:*)", "Bash(dotnet format:*)",
      "Bash(docker compose:*)", "Bash(docker ps:*)", "Bash(docker logs:*)",
      "Bash(git status:*)", "Bash(git diff:*)", "Bash(git log:*)", "Bash(git add:*)", "Bash(git checkout:*)",
      "Bash(npx @stoplight/spectral-cli:*)"
    ],
    "deny": ["Read(./.env)", "Read(./**/*.pem)", "Read(./**/secrets/**)"]
  }
}
```

Then create `CLAUDE.md` in the repo root with exactly this content. Claude Code reads it at the start of every session, so every prompt in this playbook can stay focused on its task.

```markdown
# Sentinel: rules for Claude Code in this repo

Sentinel is an autonomous AI SRE built in 48 hours by 3 developers. It detects a production symptom from telemetry,
investigates, finds the root cause in telemetry and code, generates a fix, tests it in a sandbox, opens a PR,
deploys staging then production through GitHub Actions with human approval, and verifies recovery.
The source of truth is docs/srs/ (SRS v1.0, features guide, telemetry guide) plus the two deep-end PDFs
in docs/srs/ (plan corrections T1..R4, which override the SRS where they disagree). Read the relevant section
before changing code.

## Authorship (strict)
- Never add Co-Authored-By trailers, "Generated with" lines, session links or any AI attribution to commits,
  PR titles, PR bodies, code comments or docs.
- Commit message format: "<TASK-ID>: <imperative summary>", e.g. "PL-07: add OTLP log ingest".
- Only commit when asked. Never push to main. Never force-push.

## Environment
- Windows 11 + PowerShell for commands you show the user. Docker Desktop (WSL2 engine). .NET 10 SDK, Node 22.
- Shell scripts (*.sh) must use LF endings and start with #!/usr/bin/env bash and set -euo pipefail.
- For every .sh tool the user runs locally, also provide a .ps1 equivalent.

## Layout and ownership (folder = owner)
- src/Sentinel.Contracts, src/Sentinel.Domain, fixtures/, contracts/, docs/srs: SHARED. Do not change without
  saying so explicitly in your summary; these need a PR approved by all three developers.
- src/Sentinel.Api, src/Sentinel.Infrastructure, src/Sentinel.Worker, deploy/, .github/workflows (except
  frontend-ci.yml), scripts/: Dev 1 (Platform & DevOps). This is the user's area.
- src/Sentinel.Application, src/Sentinel.Agents, tests/Sentinel.AgentTests: Dev 2. Do not edit.
- frontend/sentinel-web, demo/PaymentsApi, demo/tools, .github/workflows/frontend-ci.yml: Dev 3. Do not edit.

## .NET conventions
- Central package management: versions only in Directory.Packages.props. Directory.Build.props sets
  net10.0, Nullable enable, ImplicitUsings enable, TreatWarningsAsErrors true, LangVersion latest.
- ASP.NET Core controllers (not minimal APIs) under /api/v1. All errors are application/problem+json
  (ProblemDetails). Validation with FluentValidation. Lists take page and pageSize (max 100).
- Configuration via IOptions with ValidateOnStart. Secrets only from environment variables or user-secrets,
  never appsettings*.json in git.
- Adapters are swapped by config: Sentinel:Adapters:<Name> = Fake | Real. Real implementations must pass the
  same contract tests as their fakes (tests/Sentinel.ContractTests).
- Use IClock, never DateTime.UtcNow, in anything testable.
- Logging: structured ILogger messages, no secrets, no request bodies.

## Tests
- xUnit v3 + Shouldly. Integration tests use Testcontainers (Postgres 16) and WebApplicationFactory.
  WireMock.Net for GitHub and Prometheus HTTP.
- Test name: Method_Condition_Expected. Every SRS test carries [Trait("Id","PL-T12")] and its category
  [Trait("Category","Integration")].
- A task is done only when dotnet build is warning-free and its listed tests pass.

## Runtime ports (docker compose)
sentinel-api 8080 | sentinel-web 5173 | postgres 5432 | prometheus 9090 | otel-collector 4317/4318 (8889 metrics)
payments staging 5101 | payments production 5201 | grafana 3000 (optional)

## Non-negotiable design rules
- The LLM never decides the next step, runs shell commands or touches production. Control flow is C#.
- Save state first, then publish events. IncidentEvents is written in the same transaction as the state.
- Per-incident gap-free sequence via Incidents.LastSequence (UPDATE ... RETURNING), never a Postgres SEQUENCE.
- Evidence is append-only (database trigger).
- External side effects (PRs, workflow dispatch) are idempotent.
- Timers are jobs with NotBefore, never Task.Delay for long waits.
- Sandbox: no internet, non-root, read-only root fs, no Docker socket inside, 1 GB / 2 CPU / 180 s.
- Bounded metric labels only (route template, status code, environment). Never ids in labels.

## When you finish a task
Summarise: files changed, how to run it (PowerShell), tests added with their ids, anything left as a fake,
and any change to shared folders.
```

Also create `.gitattributes`:

```text
* text=auto eol=lf
*.ps1 text eol=crlf
*.cmd text eol=crlf
*.sln text eol=crlf
*.png binary
*.jpg binary
```

### 0.6 First commit

Copy the five SRS-family PDFs into `docs\srs\`, then commit and push the skeleton.

```powershell
mkdir docs\srs, docs\adr, docs\handover, docs\components -Force | Out-Null
# copy the SRS, features guide, telemetry guide and both deep-end PDFs into docs\srs\
dotnet new gitignore
Add-Content .gitignore "`n.env`n*.env.local`n.claude/settings.local.json`ncoverage/`nTestResults/`n*.pem"
git add .
git commit -m "J-01: repository skeleton, Claude Code rules, line endings"
git log -1 --format=full     # confirm: no Co-Authored-By line
git push -u origin main
```

### 0.7 GitHub repository settings

Do these in the browser or with `gh`. Branch protection is applied at the end of J-01, once CI exists.

1. **Visibility:** make the repo public if you take the recommendation (Settings → General → Danger zone).
2. **Collaborators:** Settings → Collaborators → add Dev 2 and Dev 3 with Write access.
3. **Actions for outside contributors (S6):** Settings → Actions → General → "Require approval for all external contributors". Workflow permissions: "Read repository contents" by default.
4. **Secret scanning and push protection:** Settings → Code security → enable both (free on public repos).
5. **Merge button:** allow squash merging only; enable "Automatically delete head branches".
6. **Labels** used by Sentinel's PRs (FR-14):

```powershell
$repo = "reagan203/sentinal-"
gh label create sentinel --repo $repo --color 5319e7 --description "PR opened by Sentinel"
gh label create "incident:INC-1042" --repo $repo --color d93f0b
gh label create dev1-platform --repo $repo --color 0e8a16
gh label create dev2-ai --repo $repo --color 1d76db
gh label create dev3-ui --repo $repo --color fbca04
```

### 0.8 How you will work every task

```powershell
git checkout main; git pull
git checkout -b pl/PL-07-otlp-ingest
claude                                   # paste the task prompt
# ...review the diff Claude Code produced, run the Verify block...
git add -A; git commit -m "PL-07: add OTLP log and span ingest"
git push -u origin HEAD
gh pr create --fill --label dev1-platform
```

At the start of a long Claude Code session, say "Read CLAUDE.md and docs/srs first" if it did not. At the end, ask "Summarise what is real, what is still fake, and what I must verify." Paste that summary into the PR body.

## Joint tasks H0–H4: what you lead

The first four hours decide whether anyone waits for anyone later. You lead J-01 (scaffold), J-05 (fakes and contract tests for your adapters) and J-06 (dev compose), and you draft the platform half of J-02 and J-03 because you implement those interfaces and routes. Dev 2 drafts the agent-side contracts and leads J-04 (golden fixture); Dev 3 reviews J-03 because the UI client is generated from it.

| Task | Hours | You | Dev 2 | Dev 3 |
| --- | --- | --- | --- | --- |
| J-01 Repo + solution scaffold | H0–H1 | Lead | Review | Review |
| J-02 Sentinel.Contracts | H1–H3 | Platform interfaces, DTOs, enums | Agent interfaces, orchestrator, LLM | Review naming |
| J-03 openapi.yaml + events.schema.json | H1–H3 | Lead (42 routes) | 18 event payloads | Review, generate client |
| J-04 Golden fixture INC-1042 | H2–H4 | deployments.json, OTLP samples | Lead | Telemetry recording from PaymentsApi prototype |
| J-05 Fakes + 16 contract tests | H3–H4 | Fakes for your 7 adapters, test base classes | ReplayLlm, ScriptedOrchestrator, ConfigurableVerifier | MSW + FakeHubConnection |
| J-06 docker-compose.dev.yml + README | H3–H4 | Lead | Run it | Run it |

### J-01 Repo, solution scaffold, branch protection, PR template \[SRS\]

**Branch:** `pl/J-01-scaffold` · **Refs:** SRS 3.1, 4, 5.2, A.4, NFR-M1 · **Done when:** all projects build; main protected with 1 approval + green CI.

```text
Read CLAUDE.md and docs/srs first. Task J-01: scaffold the Sentinel solution exactly as SRS section 5.2.

Create, at the repo root:
1. global.json pinning the installed .NET 10 SDK (rollForward: latestFeature).
2. Sentinel.sln (use: dotnet new sln -n Sentinel --format sln) with solution folders src and tests.
3. Directory.Build.props: TargetFramework net10.0, Nullable enable, ImplicitUsings enable,
   TreatWarningsAsErrors true, LangVersion latest, GenerateDocumentationFile true (for Contracts and Domain only;
   suppress CS1591 elsewhere), RestorePackagesWithLockFile true, Deterministic true.
4. Directory.Packages.props with ManagePackageVersionsCentrally true. Pin exact current stable versions
   compatible with net10.0 for: Microsoft.EntityFrameworkCore, Npgsql.EntityFrameworkCore.PostgreSQL,
   Microsoft.EntityFrameworkCore.Design, Microsoft.AspNetCore.OpenApi, Scalar.AspNetCore, FluentValidation,
   FluentValidation.DependencyInjectionExtensions, Microsoft.Extensions.Http.Resilience, Octokit,
   System.IdentityModel.Tokens.Jwt, Microsoft.AspNetCore.Authentication.JwtBearer, Docker.DotNet,
   OpenTelemetry.Extensions.Hosting, OpenTelemetry.Exporter.OpenTelemetryProtocol,
   OpenTelemetry.Instrumentation.AspNetCore, OpenTelemetry.Instrumentation.Http,
   OpenTelemetry.Instrumentation.EntityFrameworkCore (prerelease is fine if no stable exists, say so),
   Stateless, Microsoft.Extensions.AI, xunit.v3, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk, Shouldly,
   NSubstitute, Testcontainers.PostgreSql, WireMock.Net, Microsoft.AspNetCore.Mvc.Testing, coverlet.collector,
   Verify.XunitV3. Check each version exists on nuget.org before pinning.
5. Projects (dotnet new classlib / webapi / worker / xunit):
   src/Sentinel.Domain, src/Sentinel.Contracts, src/Sentinel.Application, src/Sentinel.Agents,
   src/Sentinel.Infrastructure, src/Sentinel.Api (webapi with controllers), src/Sentinel.Worker (worker service),
   tests/Sentinel.UnitTests, tests/Sentinel.IntegrationTests, tests/Sentinel.AgentTests, tests/Sentinel.ContractTests.
   References (dependencies point inwards only):
   Contracts -> Domain; Application -> Contracts, Domain; Agents -> Application, Contracts, Domain;
   Infrastructure -> Contracts, Domain; Api -> Infrastructure, Application, Agents, Contracts;
   Worker -> Infrastructure, Application, Agents, Contracts; tests reference what they test.
   Remove template boilerplate (WeatherForecast, Class1, UnitTest1).
6. Empty folder structure with a one-line README.md in each (not .gitkeep), describing purpose and owner:
   src/Sentinel.Infrastructure/{Persistence,Telemetry,GitHub,Sandbox,Realtime,Fakes},
   src/Sentinel.Api/{Controllers,Hubs,Webhooks}, src/Sentinel.Worker/Jobs,
   src/Sentinel.Application/{Orchestration,UseCases}, src/Sentinel.Agents/{Investigation,Diagnosis,CodeAnalysis,
   Remediation,Verification,Prompts}, frontend/sentinel-web, demo/PaymentsApi, demo/tools, fixtures/inc-1042,
   contracts, deploy, scripts, docs/{adr,handover,components,runbook}.
7. Sentinel.Api: GET /health (returns 200 {"status":"ok"}) and GET /version (returns the assembly informational
   version and git sha from an env var SENTINEL_GIT_SHA, default "dev"). Listen on http://localhost:8080 in
   launchSettings.
8. .editorconfig (C# conventions, 4 spaces, LF, file-scoped namespaces as warning).
9. .github/pull_request_template.md with headings: Task id and summary; What is real / what is still fake;
   Tests added (ids); How to verify (PowerShell); Shared folders touched (Contracts/Domain/fixtures/contracts: yes/no).
   No AI attribution anywhere.
10. .github/CODEOWNERS mapping folders to owners by role comment (# Dev 1 platform, # Dev 2 ai, # Dev 3 ui) using
    the placeholder handles @DEV1 @DEV2 @DEV3 that I will replace.
11. README.md: one-paragraph product summary (SRS front page), prerequisites (Step 0 tool list with versions),
    quickstart placeholder (filled by J-06), repo map (ownership table), branch/commit conventions (SRS A.4).

Verify with: dotnet restore; dotnet build -warnaserror; dotnet test (zero tests is fine). Fix anything that fails.
Then list the exact files you created. Do not commit.
```

**Why this matters.** Central package management and lock files mean all three laptops, CI and the sandbox image restore identical package versions (S1 depends on this). The inward-only references enforce the SRS architecture: if Infrastructure ever needs Application, the compiler stops you.

**Verify**

```powershell
dotnet build Sentinel.sln -warnaserror
dotnet run --project src/Sentinel.Api &   # or a second terminal
curl.exe -s http://localhost:8080/health; curl.exe -s http://localhost:8080/version
```

**Branch protection (run after PL-01 has run once, so the check name exists).** On a public repo or a paid plan:

```powershell
$repo = "reagan203/sentinal-"
@'
{ "required_status_checks": { "strict": true, "contexts": ["backend-ci / build-test"] },
  "enforce_admins": false,
  "required_pull_request_reviews": { "required_approving_review_count": 1, "dismiss_stale_reviews": true },
  "restrictions": null, "required_linear_history": true, "allow_force_pushes": false, "allow_deletions": false }
'@ | gh api -X PUT "repos/$repo/branches/main/protection" --input -
```

Add `frontend-ci / build` to `contexts` once Dev 3's workflow has run. `enforce_admins: false` lets you, the admin, merge an emergency fix at H45; never use it otherwise.

### J-02 Sentinel.Contracts: the platform half \[SRS, shared\]

**Branch:** `pl/J-02-contracts` (pair with Dev 2 on one branch) · **Refs:** SRS A.1, 6, 9, 10.2, 13.1 · **Done when:** merged, both seniors approved, XML docs on every member.

```text
Read CLAUDE.md, SRS appendix A.1, section 6 (states), section 9 (data model) and section 13.1. Task J-02 (platform
half): write the contracts that Dev 1 implements and the domain types they need. Dev 2 writes ILlmProvider,
IOrchestrator, IIncidentAgent, IDeploymentVerifier and the agent records in the same PR; do not invent those beyond
the exact signatures in A.1.

In src/Sentinel.Domain:
- IncidentState enum with exactly the 25 states from section 6 (order: happy path first, then branches).
- Enums: Severity, EvidenceType (Metric, Log, Trace, Deployment, Commit, CodeRef), FindingKind, RemediationKind,
  ValidationOutcome (Passed, Failed, Inconclusive), ApprovalDecision, DeploymentType (Normal, Fix, Rollback),
  DeploymentStatus, PipelineRunStatus (Queued, InProgress, Completed) and PipelineConclusion, UserRole
  (Approver, Viewer), VerificationResultKind (Pending, Passed, Failed, Inconclusive).
- Entities as plain classes matching the 20 tables in section 9 (Incident, IncidentEvent, EvidenceItem, Finding,
  AgentRun, Remediation, ValidationRun, Approval, Deployment, PipelineRun, ...). Incident has LastSequence (int)
  and WorkflowVersion (int, default 1) in addition to the SRS columns (deep-end O3 and O5). Evidence has no setters
  after construction.
- InvalidTransitionException, ConcurrencyException, NotFoundException.

In src/Sentinel.Contracts (namespace Sentinel.Contracts):
- ITelemetryQuery, IRepositoryReader, ISandboxRunner, IPipelineGateway, IIncidentStore, IEventPublisher,
  IPatchWorkspace, IClock with the exact signatures from A.1.
- Records: MetricPoint(DateTimeOffset Timestamp, double Value, IReadOnlyDictionary<string,string> Labels),
  LogRecord, TraceSummary (TraceId, RootName, DurationMs, Status, SlowestSpanName, SlowestSpanMs, StartTime),
  RepoFile (Path, Content, BlobSha), CommitInfo (Sha, Message, Author, CommittedAt, ChangedFiles),
  SandboxRequest (RepositoryId, BaseSha, UnifiedDiff, TestFilter?, Timeout), SandboxResult (Outcome, Passed,
  Failed, Skipped, FailedTests, Logs, DurationMs), OpenPrRequest (RepositoryId, IncidentKey, BranchName, Title,
  Body, Labels, UnifiedDiff, BaseSha), PullRequestInfo (Number, Url, Branch, HeadSha), PipelineRunInfo (RunId,
  Workflow, Status, Conclusion?, Url, Jobs), PipelineEvent, WorkspaceHandle, IncidentEventEnvelope matching SRS
  10.3 (IncidentId, IncidentKey, Sequence, Type, OccurredAt, Payload as JsonElement).
- IncidentEventTypes static class with the 18 event names from 10.2 as const strings.
- MetricNames static class: one place for every metric name used by detection, verifier and UI (Prometheus names:
  http_server_request_duration_seconds_count / _bucket, db_pool_connections_in_use, db_pool_connections_max,
  http_server_active_requests) and label names (service_name, deployment_environment, http_response_status_code,
  http_route). This avoids metric-name drift (telemetry guide section 7).
- IJobScheduler (addition beyond A.1, agree it with Dev 2 now): Task<Guid> EnqueueAsync(string kind, Guid?
  incidentId, JsonElement? payload, DateTimeOffset? notBefore, CancellationToken ct). The orchestrator uses it to
  re-queue itself after external triggers and to schedule durable timers (deep-end O4). Dev 1 implements it in PL-10.
- AdapterMode enum (Fake, Real) and SentinelAdapterOptions (one AdapterMode property per contract) bound from
  configuration section Sentinel:Adapters.
Every public type and member gets an XML doc comment explaining the contract, including edge cases the contract
tests will check (e.g. "unknown service returns empty, never throws" from CT-03). Build warning-free.
```

**Why this matters.** At C0 these files freeze. After that, a change needs all three developers' approval and a version bump. Spend the extra 20 minutes on the XML docs: they become the specification Dev 2 codes against while you are building the real adapters.

### J-03 openapi.yaml and events.schema.json \[SRS, shared\]

**Branch:** `pl/J-03-openapi` · **Refs:** SRS 10.1–10.4, FR-21, FR-22, CT-14, CT-15 · **Done when:** Spectral lints clean; Dev 3 generates the orval client from it.

```text
Read CLAUDE.md and SRS section 10. Task J-03: write contracts/openapi.yaml (OpenAPI 3.1) and
contracts/events.schema.json (JSON Schema 2020-12).

openapi.yaml:
- servers: http://localhost:8080/api/v1. Every one of the 42 routes in 10.1, each with a unique operationId in
  camelCase (orval uses these as function names), a tag per area (auth, projects, services, telemetry-ingest,
  incidents, remediations, deployments, webhooks, system), request and response schemas under components/schemas,
  and the status codes each route really returns: 200/201/202, 400 validation, 401, 403, 404, 409 (wrong state),
  429 (rate limit), all errors as application/problem+json using a shared ProblemDetails schema.
- Security schemes: bearerAuth (JWT) globally; override with security: [] for /auth/login, /health, /version;
  collectorToken (bearer) for /ingest/*; webhooks/github documents the X-Hub-Signature-256, X-GitHub-Event and
  X-GitHub-Delivery headers and returns 202.
- List routes take page (default 1) and pageSize (default 20, max 100) and return { items, page, pageSize, total }.
- GET /incidents/{id}/timeline takes afterSequence (integer, optional) and returns envelopes ordered by sequence.
- POST /deployments and GET /deployments/{id}/verification exactly as SRS 10.4, including verificationUrl.
- Realistic examples taken from INC-1042 (incident key INC-1042, service payments-api, version 1.4.2,
  commit 9c41e2d) on the main schemas so MSW mocks look real.
events.schema.json:
- A top-level envelope schema (SRS 10.3) with a oneOf over the 18 event payload schemas, discriminated by type,
  payload fields exactly as 10.2. Events carry ids and short summaries only (deep-end R2), never diffs or log dumps.
Add .spectral.yaml extending spectral:oas with operation-operationId, operation-tags and
oas3-valid-media-example as errors. Run: npx @stoplight/spectral-cli lint contracts/openapi.yaml and fix all
errors and warnings. Also validate events.schema.json compiles (use npx ajv-cli compile --spec=draft2020).
Print the route count from the spec to prove it is 42.
```

**Why this matters.** Dev 3 builds every screen against MSW mocks generated from this file, and CT-14 (yours) fails CI if your controllers drift from it. A sloppy spec here costs Dev 3 hours on Day 2.

### J-04 Golden fixture INC-1042: your parts \[SRS, shared\]

Dev 2 leads J-04. You contribute three things, and you check one deep-end fix.

- `fixtures/inc-1042/deployments.json`: v1.4.1 (good) and v1.4.2 (bad, commit `9c41e2d`) with environment, image tag `ghcr.io/<owner>/payments-api:1.4.2-9c41e2d`, timestamps 4 minutes before the incident.
- `fixtures/otlp/logs-sample.json` and `fixtures/otlp/traces-sample.json`: 20 log records and 5 traces in real OTLP/HTTP JSON form (as the Collector's `otlphttp` exporter sends them, `resourceLogs[].scopeLogs[].logRecords[]`). PL-07's tests post these.
- `fixtures/inc-1042/telemetry/metrics.json` series names must equal `MetricNames` from J-02.
- **\[DEEP\] T4:** every pool-timeout log line in the fixture must use Npgsql's real text, "The connection pool has been exhausted, either raise 'Max Pool Size' (currently 100) or 'Timeout' (currently 15 seconds)", not the invented "Timeout acquiring database connection after 30000 ms" from the SRS examples. Ask Dev 3 to copy the exact message from a real PaymentsApi run.

### J-05 Fakes for your adapters and the contract test base classes \[SRS\]

**Branch:** `pl/J-05-fakes` · **Refs:** SRS 13.1, 13.3, 15 (CT-01..CT-16) · **Done when:** every fake passes its contract tests in CI.

```text
Read CLAUDE.md and SRS section 13 and the CT rows of section 15. Task J-05 (platform side).

The key design: every contract test lives in an ABSTRACT generic base class in tests/Sentinel.ContractTests, e.g.
  public abstract class IncidentStoreContract { protected abstract Task<IIncidentStore> CreateSutAsync(); ... }
The fake gets a concrete subclass now (InMemoryIncidentStoreContractTests : IncidentStoreContract). Later, the real
implementation adds one more subclass (EfIncidentStoreContractTests) that spins up Postgres via Testcontainers.
The same test bodies prove both behave identically (SRS 13.3 swap protocol).

1. Fakes in src/Sentinel.Infrastructure/Fakes:
   - FixtureTelemetryQuery: reads fixtures/inc-1042/telemetry/*.json; filters by window; ascending time; log search
     respects text filter (case-insensitive contains) and limit (cap 200); unknown service returns empty.
   - SnapshotRepositoryReader: reads fixtures/inc-1042/repo (files + a commits.json with 3 commits and diffs).
   - TempDirWorkspace: copies the snapshot to a temp dir, runs git apply on the diff, returns a handle; disposes.
   - ScriptedSandboxRunner: returns Passed or Failed according to fixture rules (a diff containing
     "await using var conn" passes; anything else fails with one failing test name) after a configurable delay.
   - SimulatedPipelineGateway: OpenPullRequest returns PR #57 with a deterministic URL; GetRun walks
     Queued -> InProgress -> Completed(Success) on timed stages using IClock; idempotent per branch name.
   - InMemoryIncidentStore: thread-safe; enforces optimistic concurrency with an integer version; evidence is
     immutable after save (attempting to change stored evidence throws).
   - RecordingEventPublisher: assigns a strictly increasing per-incident sequence starting at 1, records events.
   - SystemClock and ManualClock (Advance(TimeSpan)).
2. Composition: src/Sentinel.Infrastructure/DependencyInjection.cs with
   services.AddSentinelAdapters(IConfiguration) reading Sentinel:Adapters:{Telemetry,Repository,Workspace,Sandbox,
   Pipeline,Store,Events} = Fake|Real. For now Real throws NotImplementedException at registration with a clear
   message "Real <X> arrives in PL-nn". Default everything to Fake in appsettings.json and
   appsettings.Demo.json.
3. Contract base classes and fake subclasses for CT-01..CT-10 and CT-13 (Dev 2 writes CT-11 and CT-12 bodies;
   leave their files with a TODO linked to AI-01/AI-02 if absent). Each test has [Trait("Id","CT-08")] and
   [Trait("Category","Contract")]. Concrete behaviours:
   CT-01 metric points ascending and inside window; CT-02 log search window + text + 200 limit; CT-03 unknown
   service empty, never throws; CT-04 file + blob sha, missing path null; CT-05 commits newest first with changed
   files; CT-06 outcome + logs + duration, failing tests are a result not an exception; CT-07 PR number + url,
   every run status maps to the enum; CT-08 save/load round trip and evidence cannot change after save; CT-09
   stale update throws ConcurrencyException; CT-10 strictly increasing sequence per incident, independent across
   incidents; CT-13 verifier Pending until the post-deploy window has elapsed (uses ManualClock).
4. CT-14 placeholder: a test that loads contracts/openapi.yaml and lists routes (real diff arrives in PL-05).
Run dotnet test --filter Category=Contract and make everything green.
```

**Why this matters.** This is the "zero blocking dependencies" promise (SRS 13). Dev 2 starts building agents at H4 on `FixtureTelemetryQuery` and `InMemoryIncidentStore`; you replace each with a real one later, and the abstract test classes prove nothing changed for Dev 2.

### J-06 docker-compose.dev.yml and README quickstart \[SRS + DEEP T1, T2\]

**Branch:** `pl/J-06-dev-compose` · **Refs:** SRS 5.3, NFR-P8, telemetry guide section 6, deep-end T1, T2, T10 · **Done when:** `docker compose up` works on all three laptops.

```text
Read CLAUDE.md, SRS 5.3 and the telemetry guide section 6. Task J-06: the developer stack.

Create docker-compose.dev.yml at the repo root with:
- postgres: postgres:16-alpine, port 5432, db sentinel, user/password from .env (POSTGRES_USER,
  POSTGRES_PASSWORD), named volume, healthcheck pg_isready every 5 s.
- otel-collector: otel/opentelemetry-collector-contrib pinned to an exact current version tag, ports 4317, 4318,
  8889 (Prometheus exporter) and 13133 (health_check extension), config mounted from
  deploy/otel-collector.yaml, env COLLECTOR_TOKEN and SENTINEL_INGEST_URL (default
  http://host.docker.internal:8080 so it reaches the API running with dotnet run on Windows), extra_hosts
  host.docker.internal:host-gateway, healthcheck on 13133.
- prometheus: prom/prometheus pinned exact version, port 9090, config deploy/prometheus.yml, flags
  --storage.tsdb.retention.time=6h --web.enable-lifecycle, healthcheck /-/ready.
- grafana (profile "observability", optional, EXT): grafana/grafana pinned, port 3000, anonymous viewer,
  provisioned Prometheus datasource from deploy/grafana/provisioning.

deploy/otel-collector.yaml (start from the telemetry guide 4.2 and apply these corrections):
- extensions: health_check on 0.0.0.0:13133.
- receivers: otlp grpc 4317 + http 4318.
- processors: memory_limiter (check_interval 1s, limit_mib 400), batch (timeout 2s), attributes/redact deleting
  db.connection_string, http.request.header.authorization, http.request.header.cookie, and a transform/redact that
  replaces bearer tokens and password=... in log bodies with ***.
- exporters: prometheus on 0.0.0.0:8889 with resource_to_telemetry_conversion enabled: true (deep-end T2, so
  service_name and deployment_environment become labels); otlphttp/sentinel with encoding json,
  logs_endpoint ${env:SENTINEL_INGEST_URL}/api/v1/ingest/otlp/logs, traces_endpoint .../traces, header
  Authorization Bearer ${env:COLLECTOR_TOKEN}, retry_on_failure enabled, sending_queue enabled.
- pipelines: metrics -> prometheus; logs and traces -> memory_limiter, attributes/redact, transform/redact,
  batch -> otlphttp/sentinel. Also a debug exporter (verbosity basic) wired only into logs, commented out.
deploy/prometheus.yml: global scrape_interval 5s and evaluation_interval 5s (deep-end T1); one job "otel-collector"
scraping otel-collector:8889; a job "sentinel-api" scraping host.docker.internal:8080/metrics (EXT, harmless
if down).
.env.example with every variable and safe dev defaults; .env is gitignored.
scripts/dev.ps1 with subcommands: up, down, reset (down -v then up), logs <service>, ps, wait (polls every
healthcheck until healthy or 120 s). And scripts/dev.sh with the same subcommands.
README.md quickstart section: copy .env.example to .env, scripts/dev.ps1 up, scripts/dev.ps1 wait, open
http://localhost:9090/targets (otel-collector UP), http://localhost:13133 (Collector healthy).
Run docker compose -f docker-compose.dev.yml config to validate. Tell me the exact image tags you pinned.
```

**Why T1 and T2 matter.** With the default 60 s metric export, Prometheus gets one point a minute and the 30 s detection windows are empty, so NFR-P1 fails silently. Without `resource_to_telemetry_conversion`, every query filtering on `service_name` returns nothing, so detection never fires and the verifier says Inconclusive. Both are config lines you own.

**Verify**

```powershell
Copy-Item .env.example .env
.\scripts\dev.ps1 up; .\scripts\dev.ps1 wait
curl.exe -s http://localhost:13133                       # {"status":"Server available"...}
curl.exe -s http://localhost:9090/api/v1/targets | Select-String '"health":"up"'
Measure-Command { .\scripts\dev.ps1 reset; .\scripts\dev.ps1 wait }   # NFR-P8 budget, aim well under 10 min
```

### Checkpoint C0 (H4): what you sign off

- [ ] J-01..J-06 merged to main; `main` protected (1 approval + green CI)
- [ ] Contracts frozen: tag the merge commit `contracts-v1` (`git tag contracts-v1; git push origin contracts-v1`)
- [ ] `dotnet test --filter Category=Contract` green on every fake
- [ ] Dev 2 and Dev 3 both ran `scripts/dev.ps1 up` successfully on their laptops
- [ ] Dev 3's frontend runs on MSW mocks generated from your `openapi.yaml`
- [ ] Everyone knows the adapter switch: `Sentinel:Adapters:<Name>` = Fake | Real

## Day 1 prompts (H4–H22): make every fake replaceable

The prompts below follow the SRS feature log in the order you build them. Each one names its branch, SRS references, deep-end fixes, tests and time box. If a task runs over its box by more than 30 minutes, ship what passes behind the Fake switch, note the gap in the PR, and move on: the SRS rule is that nobody is ever blocked, including you.

### PL-01 Backend CI workflow \[SRS\]

**Branch:** `pl/PL-01-backend-ci` · **Time:** H4–H5 · **Refs:** NFR-M1, SRS 11.2 · **Deep:** S6 (no self-hosted runner for PRs) · **Done when:** runs on every PR in under 4 minutes and blocks merge on failure.

```text
Read CLAUDE.md and SRS 11.2 and NFR-M1. Task PL-01: create .github/workflows/backend-ci.yml.

Requirements:
- name: backend-ci. Triggers: pull_request to main and push to main, with paths filter src/**, tests/**,
  contracts/**, fixtures/**, Directory.*.props, global.json, Sentinel.sln, .github/workflows/backend-ci.yml.
  Also workflow_dispatch.
- permissions: contents: read, checks: write, pull-requests: write (for the coverage comment only).
- concurrency: group backend-ci-${{ github.ref }}, cancel-in-progress: true (safe for CI, never for deploys).
- ONE job with id build-test (the required status check will be "backend-ci / build-test"), runs-on
  ubuntu-latest (GitHub-hosted, never self-hosted: deep-end S6), timeout-minutes 10.
  Steps: checkout; actions/setup-dotnet using global-json-file with cache: true and
  cache-dependency-path **/packages.lock.json; dotnet restore --locked-mode; dotnet build --no-restore
  -c Release -warnaserror; then three test steps so failures are easy to read:
    1) Unit + Contract: dotnet test --no-build -c Release --filter "Category=Unit|Category=Contract"
    2) Integration: --filter "Category=Integration" (Testcontainers works on ubuntu-latest because Docker is
       installed; set TESTCONTAINERS_RYUK_DISABLED=false)
    3) Agent tests: --filter "Category=Agent" (Dev 2's, replay only, no API keys)
  Each with --logger "trx;LogFileName=<step>.trx" --results-directory TestResults and
  --collect:"XPlat Code Coverage".
  Merge coverage with ReportGenerator (dotnet tool, pinned version in .config/dotnet-tools.json) into
  Cobertura + MarkdownSummaryGithub, append the summary to $GITHUB_STEP_SUMMARY.
  Coverage gate (NFR-M1: >= 70% line coverage on Sentinel.Application and Sentinel.Agents): implement as a
  small PowerShell-free bash step that reads the Cobertura XML. Controlled by a repository variable
  COVERAGE_ENFORCE (default "false" until checkpoint C3, then "true"); when false it only warns.
  Upload TestResults/ and the coverage report as artifacts (retention 7 days) even on failure (if: always()).
- A second lightweight job openapi-lint (runs in parallel): npx @stoplight/spectral-cli lint
  contracts/openapi.yaml --fail-severity=warn.
- [EXT] A third job secrets-scan using gitleaks/gitleaks-action pinned to a version tag, on pull_request only.
Also add a dotnet tool manifest .config/dotnet-tools.json with dotnet-reportgenerator-globaltool and dotnet-ef
pinned. Add docs/components/ci.md explaining each job, how to run the same steps locally in PowerShell, and how
to read a failure. Do not commit.
```

**How it works.** One required job keeps branch protection simple: the context name `backend-ci / build-test` is what J-01's protection rule waits for. Splitting tests into three steps means a red X tells you at a glance whether it is your integration tests or Dev 2's agent tests. The coverage gate starts as a warning because Dev 2's projects are thin on Day 1; flipping `COVERAGE_ENFORCE` at C3 makes NFR-M1 real without blocking early merges.

**Verify**

```powershell
git push -u origin HEAD; gh pr create --fill --label dev1-platform
gh run watch                       # watch the run; note the total duration (target < 4 min)
gh pr checks                       # "backend-ci / build-test" must appear
# Prove it blocks: push a commit with a failing test, confirm the PR shows red and Merge is disabled, then revert
```

**Done when**

- [ ] Workflow runs on the PR in under 4 minutes (cached run)
- [ ] A deliberately failing test turns it red and merge is blocked
- [ ] Branch protection from J-01 applied with `backend-ci / build-test` as the required check
- [ ] `docs/components/ci.md` written

### PL-03 EF Core schema and migrations for all 20 tables \[SRS + DEEP O3, R4\]

**Branch:** `pl/PL-03-schema` · **Time:** H5–H8 · **Refs:** FR-06, SRS 9, NFR-R2 · **Deep:** O3 (LastSequence), O5 (WorkflowVersion), R4 (migrate once) · **Tests:** PL-T01, PL-T02, PL-T03 · **Done when:** migrations go up and down on an empty Postgres; evidence is immutable.

```text
Read CLAUDE.md and SRS section 9 carefully. Task PL-03: the PostgreSQL 16 schema with EF Core 10 + Npgsql.

1. src/Sentinel.Infrastructure/Persistence/SentinelDbContext.cs with a DbSet per table and one
   IEntityTypeConfiguration<T> class per entity in Persistence/Configurations/. Table names exactly as SRS 9
   (PascalCase, plural). All 20 SRS tables, plus three infrastructure tables I need later, documented as
   additions beyond the SRS:
     Jobs (Id uuid, Kind, IncidentId uuid null, Payload jsonb, NotBefore timestamptz, LeasedUntil timestamptz,
       LeaseOwner text null, FencingToken bigint, Attempts int, Status, TraceParent text null, CreatedAt,
       CompletedAt null, LastError text null; index on (Status, NotBefore); partial unique index on IncidentId
       where Status in ('Queued','Running') so one active job per incident) - for PL-10, deep-end O2/O4/T9.
     WebhookDeliveries (DeliveryId text PK, Event text, ReceivedAt, ProcessedAt null, Status, RawBody jsonb,
       Error text null) - for PL-15, deep-end O6.
     IdempotencyKeys (Key text PK, Operation, Result jsonb, CreatedAt) - for PL-14, deep-end O1.
2. Column rules: uuid PKs with a default of gen_random_uuid() unless the SRS says bigserial; timestamptz for all
   times; enums stored as text with HasConversion<string>() and a CHECK constraint listing allowed values;
   JSONB columns (Attributes, Payload, Input, Output, Content, Report, Baseline, Post) mapped as JsonDocument or
   string with HasColumnType("jsonb"); Findings.EvidenceIds as uuid[]; Findings.Confidence numeric(3,2).
3. Incidents: Key unique; Fingerprint indexed; RowVersion mapped to the xmin system column as a concurrency token
   (Npgsql: property of type uint, IsRowVersion()); LastSequence int not null default 0 (deep-end O3);
   WorkflowVersion int not null default 1 (deep-end O5).
4. IncidentEvents: unique index (IncidentId, Sequence). PipelineRuns: DeliveryId unique. Users: Email unique.
5. TelemetryLogs: a stored generated column BodyTsv tsvector GENERATED ALWAYS AS (to_tsvector('simple',
   coalesce("Body",''))) STORED with a GIN index; btree index (ServiceName, Timestamp DESC); index on TraceId.
   TelemetrySpans: index (TraceId), (ServiceName, StartTime DESC), (ServiceName, DurationMs DESC).
6. Evidence append-only (SRS 9 rule): in the migration, raw SQL creating a plpgsql function
   evidence_is_append_only() that RAISES EXCEPTION 'Evidence is append-only' and a trigger BEFORE UPDATE OR
   DELETE ON "Evidence" FOR EACH ROW. Make the Down() migration drop both.
7. Migrations in src/Sentinel.Infrastructure/Persistence/Migrations, with an IDesignTimeDbContextFactory reading
   SENTINEL_DB (default the dev connection string from .env.example) so dotnet ef works from the repo root:
   dotnet ef migrations add InitialSchema -p src/Sentinel.Infrastructure -s src/Sentinel.Api.
8. Run-once migrations (deep-end R4): Sentinel.Api gets a command-line mode: if args[0] == "migrate" it applies
   migrations (with a Postgres advisory lock so two copies cannot race) and exits 0. Neither the API nor the worker
   calls Database.Migrate() at normal startup. Add "migrate" to scripts/dev.ps1 and scripts/dev.sh.
9. Tests in tests/Sentinel.IntegrationTests/Persistence with a shared PostgresFixture (Testcontainers
   postgres:16-alpine, one container per test collection):
   - PL-T01 MigrationsApplyAndRollBack: apply all migrations to an empty DB, assert all 23 tables exist, migrate
     to "0", assert they are gone.
   - PL-T02 EvidenceUpdateOrDelete_IsRejectedByTrigger: insert evidence, assert UPDATE and DELETE via raw SQL
     both throw PostgresException with the trigger message.
   - PL-T03 JsonbColumns_RoundTripWithoutLoss: AgentRuns.Input/Output and ValidationRuns.Report with nested
     objects, arrays, unicode and large numbers round-trip byte-equivalent (compare normalised JSON).
   Traits: Id and Category=Integration.
10. docs/components/persistence.md: an ER summary (table list grouped by area), the three extra tables and why,
    how to add a migration, how to reset the dev DB, and the append-only and sequence rules.
Build warning-free and run the three tests.
```

**How it works.** `xmin` is a system column Postgres changes on every row update, so EF can use it as a free version number: if two writers load version 812 and both save, the second save matches zero rows and EF throws. That is how PL-04 implements CT-09 without any extra column. The trigger makes evidence immutable at the database level, so even a bug in your store, or a hand-written SQL fix at 3 a.m., cannot rewrite history. The three extra tables are cheap to add now and save a migration on Day 2.

**Verify**

```powershell
.\scripts\dev.ps1 up
dotnet run --project src/Sentinel.Api -- migrate
docker compose -f docker-compose.dev.yml exec postgres psql -U sentinel -d sentinel -c "\dt"
docker compose -f docker-compose.dev.yml exec postgres psql -U sentinel -d sentinel -c "UPDATE \"Evidence\" SET \"Source\"='x'"   # must error (0 rows is also fine: insert one first to see the exception)
dotnet test tests/Sentinel.IntegrationTests --filter "Id=PL-T01|Id=PL-T02|Id=PL-T03"
```

**Done when**

- [ ] 20 SRS tables + Jobs, WebhookDeliveries, IdempotencyKeys created by one migration
- [ ] Up and down both clean (PL-T01); evidence trigger works (PL-T02); JSONB lossless (PL-T03)
- [ ] `migrate` mode exists; no auto-migrate at startup
- [ ] `docs/components/persistence.md` written

### PL-04 Real IIncidentStore on EF Core \[SRS\]

**Branch:** `pl/PL-04-ef-store` · **Time:** H8–H9 · **Refs:** FR-06, SRS 9 rules, 13.1 · **Deep:** O2 (fencing via xmin) · **Tests:** CT-08, CT-09 (real), PL-T04, PL-T05 · **Done when:** passes CT-08/09; optimistic concurrency on Incidents.

```text
Read CLAUDE.md, the IIncidentStore XML docs in Sentinel.Contracts, and the InMemoryIncidentStore fake. Task PL-04:
src/Sentinel.Infrastructure/Persistence/EfIncidentStore.cs implementing IIncidentStore with exactly the fake's
observable behaviour.

- GetAsync loads the full aggregate: incident + evidence + findings + investigations + agent runs + remediations
  (+ validation runs + approvals), AsSplitQuery, AsNoTracking for reads; returns null when missing.
- SaveAsync upserts the incident and its new child rows in one transaction, using the RowVersion (xmin) loaded
  with the aggregate as the concurrency token. Map DbUpdateConcurrencyException to the domain
  ConcurrencyException with the incident id in the message. This is also the fencing check from deep-end O2: a
  stale writer always loses.
- AppendEvidenceAsync only inserts (never updates) evidence rows; duplicates by Id are ignored, not errors.
- Findings: before saving, verify every EvidenceIds element exists for that incident (single query with
  = ANY(@ids)); otherwise throw a domain exception naming the missing ids (SRS 9 rule; protects AI-T22).
- Register as the Real implementation for Sentinel:Adapters:Store in AddSentinelAdapters; DbContext uses a pooled
  factory, connection string from ConnectionStrings:Sentinel, Npgsql retry on transient failure enabled.
- Contract tests: add EfIncidentStoreContractTests deriving from the J-05 IncidentStoreContract base class,
  creating the SUT on the shared PostgresFixture (migrated DB, fresh schema per test class or a truncate between
  tests). CT-08 and CT-09 must pass unchanged.
- New integration tests:
  PL-T04 FullAggregate_SavesAndReloadsIdentically: build an incident with 9 evidence items, 3 findings, 4 agent
  runs, 1 remediation + validation run; save, reload, compare with Shouldly (ignore RowVersion).
  PL-T05 ConcurrentStatusUpdates_ExactlyOneSucceeds: load the same incident twice in two scopes, change state in
  both, save both in parallel with Task.WhenAll; assert exactly one ConcurrencyException.
- docs/components/incident-store.md: aggregate boundaries, concurrency model, what callers must do on
  ConcurrencyException (reload and re-decide, never blindly retry the same write).
Run dotnet test --filter "Id=CT-08|Id=CT-09|Id=PL-T04|Id=PL-T05".
```

**How it works.** The contract test base class is the whole point of J-05: you add one subclass and get the exact assertions Dev 2's orchestrator was built against. If CT-08 fails on EF but passes on the fake, the bug is yours, not theirs.

**Verify**

```powershell
dotnet test tests/Sentinel.ContractTests --filter "Id=CT-08|Id=CT-09"
dotnet test tests/Sentinel.IntegrationTests --filter "Id=PL-T04|Id=PL-T05"
# Flip it on locally: in src/Sentinel.Api/appsettings.Development.json set Sentinel:Adapters:Store = Real, run the API
```

**Done when**

- [ ] CT-08, CT-09 green on both fake and EF implementations
- [ ] PL-T04, PL-T05 green
- [ ] `Store=Real` works in the API; default in `appsettings.Demo.json` flips at C1

### PL-07 Telemetry pipeline: Collector, Prometheus, OTLP log and span ingest \[SRS + DEEP T1, T2, T10\]

**Branch:** `pl/PL-07-otlp-ingest` · **Time:** H9–H12 · **Refs:** FR-03, NFR-S3, telemetry guide 4–8 · **Deep:** T1, T2, T10 (cardinality) · **Tests:** PL-T06, PL-T07, PL-T08, PL-T09 · **Done when:** logs and spans are queryable in Postgres less than 5 s after emit; secrets redacted.

```text
Read CLAUDE.md, the telemetry guide sections 4-8 in docs/srs, deploy/otel-collector.yaml and
deploy/prometheus.yml from J-06. Task PL-07: OTLP ingest into Postgres.

1. Controller src/Sentinel.Api/Controllers/IngestController.cs:
   POST /api/v1/ingest/otlp/logs and POST /api/v1/ingest/otlp/traces.
   - Accept OTLP/HTTP JSON only (Content-Type application/json); anything else returns 415 problem+json.
   - The Collector's otlphttp exporter gzips by default: enable ASP.NET Core request decompression
     (app.UseRequestDecompression) for these routes. Max body 8 MB.
   - Authentication: a custom "CollectorToken" authentication scheme that compares the bearer token to
     Sentinel:Ingest:CollectorToken with CryptographicOperations.FixedTimeEquals. Missing/wrong token = 401.
   - Response follows the OTLP spec: 200 with {"partialSuccess":{}} or with rejectedLogRecords/rejectedSpans counts.
2. Parser src/Sentinel.Infrastructure/Telemetry/Otlp/OtlpJsonParser.cs using System.Text.Json (no protobuf):
   resourceLogs[].resource.attributes + scopeLogs[].logRecords[] and resourceSpans[].scopeSpans[].spans[].
   Handle: timeUnixNano/startTimeUnixNano as strings, traceId/spanId as hex strings (OTLP JSON encoding), body as
   AnyValue (stringValue, or kvlistValue serialised to JSON), attribute values of every AnyValue type,
   severityText falling back to severityNumber mapping, status.code for spans, DurationMs from end - start.
   service.name and deployment.environment come from resource attributes; default "unknown".
3. Redactor src/Sentinel.Infrastructure/Telemetry/Redaction/SecretRedactor.cs (ISecretRedactor), applied to
   log Body and every attribute value BEFORE storage (NFR-S3, defence in depth behind the Collector):
   bearer tokens, Authorization headers, password=/pwd= pairs, Npgsql/SQL connection strings (mask Password),
   GitHub tokens (ghp_, gho_, ghs_, ghu_, github_pat_), JWTs (three base64url segments), private key blocks,
   and [EXT] card numbers (13-19 digits passing Luhn). Replace with "***" keeping a short prefix for context
   (e.g. "Bearer ***"). Compiled regexes with timeouts. Also used later for prompts and logs (PL-19).
4. Writer src/Sentinel.Infrastructure/Telemetry/TelemetryWriter.cs: bulk insert into TelemetryLogs and
   TelemetrySpans with Npgsql binary COPY (NpgsqlBinaryImporter), one transaction per request. Target: 2,000
   records in < 200 ms.
5. Collector/Prometheus config review (deep-end): confirm prometheus.yml scrape_interval 5s (T1) and the
   Collector's resource_to_telemetry_conversion enabled (T2). Add a filter processor so logs whose
   service.name starts with "sentinel-" are NOT forwarded to Sentinel's own ingest (prevents an ingest feedback
   loop when Sentinel exports its own logs later).
6. Cardinality guard (deep-end T10): a unit test that scans demo/PaymentsApi and src for metric tag names like
   payment_id, user_id, order_id, request_id, email in AddTag/TagList/KeyValuePair usage and fails if found.
7. Tests (traits Id + Category):
   - PL-T06 (Integration): Testcontainers Postgres + otel/opentelemetry-collector-contrib (same pinned tag as
     compose) configured with the repo's collector config. Start the API with WebApplicationFactory.UseKestrel()
     on a free port, expose it to containers with TestcontainersSettings.ExposeHostPortsAsync, and point the
     Collector at http://host.testcontainers.internal:<port>. Send one OTLP log (HTTP JSON to the Collector's
     4318) with a trace id; poll Postgres every 250 ms; assert the row exists with trace id and service name in
     under 5 s.
   - PL-T07 (Integration): post fixtures/otlp/traces-sample.json directly to the API; assert parent/child links
     (ParentSpanId) and DurationMs are correct.
   - PL-T08 (Unit): table-driven redactor test covering every pattern above plus a negative case that leaves
     normal text untouched.
   - PL-T09 (Integration): Collector + Prometheus containers on one Testcontainers network; emit metrics with an
     OpenTelemetry MeterProvider (OTLP exporter, export interval 1 s) for http.server.request.duration and
     db.pool.connections_in_use with service.name payments-api; poll the Prometheus HTTP API until
     http_server_request_duration_seconds_count{service_name="payments-api"} and
     db_pool_connections_in_use{service_name="payments-api"} both return data (fail after 30 s). This test proves
     T2 is fixed.
8. docs/components/telemetry-pipeline.md: the app -> Collector -> Prometheus / Sentinel chain with ports, what
   is redacted where, how to debug (Collector debug exporter, Prometheus /targets, psql queries), the 5 s
   freshness budget (2 s batch + COPY + query window ending 10 s in the past).
```

**How it works.** The Collector does the heavy lifting (receiving OTLP, batching, redacting, converting metrics to Prometheus format); your code only parses JSON and writes rows. Metrics never touch Postgres, which is why PL-T09 talks to Prometheus. Two gotchas cost people hours: the Collector gzips by default (hence request decompression), and OTLP JSON encodes trace ids as hex, not base64 as protobuf-to-JSON tools sometimes do.

**Verify**

```powershell
.\scripts\dev.ps1 up; dotnet run --project src/Sentinel.Api
# Send the sample log straight to the Collector, which forwards to the API
curl.exe -s -X POST http://localhost:4318/v1/logs -H "Content-Type: application/json" --data-binary "@fixtures/otlp/logs-sample.json"
Start-Sleep 3
docker compose -f docker-compose.dev.yml exec postgres psql -U sentinel -d sentinel -c 'select "ServiceName","Severity",left("Body",60),"TraceId" from "TelemetryLogs" order by "Id" desc limit 5'
dotnet test --filter "Id=PL-T06|Id=PL-T07|Id=PL-T08|Id=PL-T09"
```

**Done when**

- [ ] Logs and spans in Postgres under 5 s (PL-T06, PL-T07)
- [ ] Redaction proven (PL-T08); Prometheus labels proven (PL-T09)
- [ ] When Dev 3's PaymentsApi runs, its metrics show at `http://localhost:9090/graph` with `service_name="payments-api"`

### Checkpoint C1 (H12): your part

- [ ] PL-03 and PL-04 merged; `Sentinel:Adapters:Store = Real` in `appsettings.Demo.json`
- [ ] PaymentsApi (Dev 3) telemetry visible in Prometheus and in `TelemetryLogs`/`TelemetrySpans`
- [ ] Tell Dev 2: the orchestrator can now run on the real store; any CT-08/09 surprise is reported to you

### PL-09 SignalR hub, IEventPublisher and event persistence \[SRS + DEEP O3, O8, R1, R2\]

**Branch:** `pl/PL-09-realtime` · **Time:** H12–H14 · **Refs:** FR-21, NFR-P4, NFR-R3, SRS 10.2–10.3 · **Deep:** O3 gap-free sequence, O8 outbox shape, R1 rejoin, R2 ids not payloads · **Tests:** CT-10 (real), PL-T10, PL-T11 · **Done when:** grouped broadcast; every event stored with a sequence number before broadcast.

```text
Read CLAUDE.md, SRS 10.2-10.3 and the IEventPublisher contract docs. Task PL-09.

1. Hub src/Sentinel.Api/Hubs/IncidentHub.cs mapped at /hubs/incidents (JSON protocol):
   - JoinIncident(Guid incidentId): adds the connection to group "incident:{id}"; LeaveIncident(Guid).
   - JoinOverview(): adds to group "overview" (EXT, for live Overview cards).
   - Strongly typed client is NOT used; the server sends method name = event type (e.g. "FindingCreated") with
     the SRS 10.3 envelope as the single argument, plus a generic "IncidentEvent" method carrying the same
     envelope so a client can subscribe once. Document both for Dev 3.
   - For now [AllowAnonymous] with a comment "PL-06 adds [Authorize]"; read the JWT from the access_token query
     string later (PL-06 wires OnMessageReceived).
2. Publisher src/Sentinel.Infrastructure/Realtime/PersistingEventPublisher.cs implementing IEventPublisher:
   a) In ONE transaction: UPDATE "Incidents" SET "LastSequence" = "LastSequence" + 1 WHERE "Id" = @id
      RETURNING "LastSequence"; then INSERT the IncidentEvents row with that sequence (deep-end O3: never a
      Postgres SEQUENCE; the row lock serialises writers per incident only). Commit.
   b) Only after commit, broadcast through IHubContext<IncidentHub> to "incident:{id}" (and "overview" for
      IncidentDetected, IncidentStateChanged, IncidentResolved, IncidentEscalated). Broadcast failures are logged,
      never thrown: the database is the source of truth and clients recover via /timeline?afterSequence (O8, R1).
   c) Return the sequence.
   Payload rule (R2): reject (ArgumentException) payloads over 16 KB; events carry ids and short summaries.
   Validate the envelope against contracts/events.schema.json in Development and in tests only (CT-15 helper).
3. Register as Real for Sentinel:Adapters:Events. Keep RecordingEventPublisher as Fake.
4. [EXT] Dev-only replay endpoint POST /api/v1/dev/replay/{incidentKey}?speed=10 (only when
   ASPNETCORE_ENVIRONMENT=Development): creates the INC-1042 incident if missing and publishes
   fixtures/inc-1042/events.json through the real publisher with the recorded relative timings divided by speed.
   This lets Dev 3 see real SignalR traffic without the orchestrator.
5. Tests:
   - CT-10 real: EfEventPublisher subclass of the J-05 contract base; strictly increasing per incident, independent
     across incidents; plus a concurrency test: 50 parallel publishes on one incident produce sequences 1..50
     with no gaps or duplicates.
   - PL-T10 (Integration): two SignalR clients (Microsoft.AspNetCore.SignalR.Client using the
     WebApplicationFactory handler); client A joins INC-1042, client B joins another incident; publish to both;
     A receives only its events in order, B only its own.
   - PL-T11 (Integration): in the client's handler, query IncidentEvents for that sequence; it must already exist
     (persisted before broadcast).
6. docs/components/realtime.md for Dev 3: hub URL, methods, groups, event names, envelope example, reconnect
   recipe (on reconnected: call JoinIncident again, then GET /timeline?afterSequence=<last seen>, dedup by
   sequence), and why payloads are small.
```

**How it works.** This is the transactional outbox shape from the deep-end O8: the event row commits with the sequence bump, SignalR is only a doorbell. If the API crashes between commit and broadcast, nothing is lost, because the client's reconnect path reads the timeline. Using `LastSequence` instead of a Postgres `SEQUENCE` matters because sequences leave gaps on rollback, and Dev 3's reducer treats a gap as "I missed something, refetch".

**Verify**

```powershell
dotnet run --project src/Sentinel.Api --environment Development
curl.exe -s -X POST "http://localhost:8080/api/v1/dev/replay/INC-1042?speed=10"
docker compose -f docker-compose.dev.yml exec postgres psql -U sentinel -d sentinel -c 'select "Sequence","Type" from "IncidentEvents" order by "Sequence"'
dotnet test --filter "Id=CT-10|Id=PL-T10|Id=PL-T11"
```

**Done when**

- [ ] 64 events from the fixture land with sequences 1..64, no gaps
- [ ] PL-T10, PL-T11, CT-10 green
- [ ] `docs/components/realtime.md` shared with Dev 3

### PL-05 Read API: projects, services, incidents, evidence, findings, timeline \[SRS\]

**Branch:** `pl/PL-05-read-api` · **Time:** H14–H16 · **Refs:** FR-01, FR-02 (routes only), FR-06, SRS 10.1 · **Deep:** R1 (afterSequence) · **Tests:** CT-14, PL-T12..PL-T15 · **Done when:** matches openapi.yaml (CT-14); errors are problem+json.

```text
Read CLAUDE.md, SRS 10.1 and contracts/openapi.yaml. Task PL-05: the read side of the API plus project/service
registration (FR-01) and the seed command.

1. Controllers in src/Sentinel.Api/Controllers (attribute routing under api/v1, [ApiController]):
   ProjectsController (POST/GET /projects, GET /projects/{id}, POST /projects/{id}/services,
   POST /projects/{id}/repositories), ServicesController (GET /services/{id}, GET /services/{id}/health,
   GET /services/{id}/metrics?name&from&to, GET/PUT detection-rules), RepositoriesController (GET
   /repositories/{id}), IncidentsController (GET /incidents with status, severity, page, pageSize; GET
   /incidents/{id}; GET /incidents/{id}/timeline?afterSequence; /evidence; /findings; /agents; /remediations;
   /report), RemediationsController GET routes (/remediations/{id}, /diff as text/x-diff, /validation),
   EnvironmentsController GET /environments, SystemController /health and /version (already exist).
   Incident routes accept either the uuid or the key (INC-1042) for {id}: resolve keys server-side.
2. Query side: read models with AsNoTracking projections straight to response DTOs (no entity leakage);
   one IncidentQueries class per area in Sentinel.Infrastructure/Persistence/Queries. Paging: page >= 1,
   1 <= pageSize <= 100, response { items, page, pageSize, total }.
   /services/{id}/health and /metrics read through ITelemetryQuery (works on the Fake today, Real after PL-08):
   health returns errorRate, p95Ms, poolPct, requestRate, status (Healthy/Degraded/Critical with thresholds
   from SRS FR-05/FR-18) and "simulated": true when the telemetry adapter is Fake (SRS 2.5 labelling rule).
3. Errors: AddProblemDetails with a customiser adding traceId; 404 for unknown ids via NotFoundException
   mapping; 400 from FluentValidation with an errors dictionary; never a stack trace outside Development.
4. OpenAPI: Microsoft.AspNetCore.OpenApi at /openapi/v1.json and Scalar UI at /scalar (Development only).
5. Seed (FR-01): "dotnet run --project src/Sentinel.Api -- seed" idempotently creates project "Acme Payments",
   service "payments-api" (Language C#) with environments staging (BaseUrl http://localhost:5101,
   RequiresApproval false) and production (http://localhost:5201, RequiresApproval true), the three detection
   rules from FR-05 (ErrorRate 0.10 min 100 requests, LatencyP95 2000 ms, PoolUsage 0.90; Windows 2) and the
   repository row (owner/name from config). Use fixed, documented uuids so fixtures and the UI can link to them.
6. CT-14 (Contract): generate the live OpenAPI document via the test host and compare it with
   contracts/openapi.yaml: same (method, path) set and the same documented status codes per operation. Routes
   that later tasks implement are listed in tests/Sentinel.ContractTests/ct14-pending.json with their task id
   (e.g. {"POST /webhooks/github": "PL-15"}); the test fails if a pending route is implemented but still listed,
   or if anything else differs. That file must be empty by checkpoint C3.
7. Tests (Integration, seeded DB): PL-T12 pagination + status/severity filters (seed 25 incidents);
   PL-T13 evidence returns source and toolCallId; PL-T14 unknown ids return 404 application/problem+json;
   PL-T15 timeline ordered by sequence and ?afterSequence=10 returns only 11+.
8. A Bruno collection in docs/api/bruno/ (EXT) with one request per implemented route and a dev environment.
9. docs/components/api.md: conventions, paging, error format, how CT-14 works, how to add a route.
```

**Verify**

```powershell
dotnet run --project src/Sentinel.Api -- seed
dotnet run --project src/Sentinel.Api --environment Development   # open http://localhost:8080/scalar
curl.exe -s "http://localhost:8080/api/v1/incidents?page=1&pageSize=5"
curl.exe -s -i http://localhost:8080/api/v1/incidents/00000000-0000-0000-0000-000000000000   # 404 problem+json
dotnet test --filter "Id=CT-14|Id=PL-T12|Id=PL-T13|Id=PL-T14|Id=PL-T15"
```

**Done when**

- [ ] CT-14 green with only later-task routes in `ct14-pending.json`
- [ ] PL-T12..PL-T15 green; seed is idempotent (run it twice)
- [ ] Dev 3 told: real API runs on :8080; switch their `VITE_API_MODE` when ready

### PL-06 Auth: seeded users, JWT, Approver and Viewer roles \[SRS\]

**Branch:** `pl/PL-06-auth` · **Time:** H16–H17 · **Refs:** FR-25, FR-13, SRS 10 (auth exceptions), 12 · **Tests:** PL-T16, PL-T17 · **Done when:** role checks enforced server-side on every write route.

```text
Read CLAUDE.md, FR-25, FR-13 and SRS 10 intro (which routes are anonymous). Task PL-06.

1. POST /api/v1/auth/login {email, password} -> {accessToken, expiresAt, user:{id,name,email,role}}; wrong
   credentials = 401 problem+json with a generic message (never say which field was wrong).
   GET /api/v1/auth/me returns the current user.
2. Passwords hashed with Microsoft.AspNetCore.Identity PasswordHasher<User> (no full Identity stack).
3. JWT: HS256, key from SENTINEL_JWT_KEY (fail startup via ValidateOnStart if shorter than 32 bytes), issuer
   "sentinel", audience "sentinel-web", lifetime 8 h (demo convenience; documented), role claim. Clock skew 30 s.
4. Schemes: JwtBearer (default); CollectorToken (from PL-07); PipelineToken: bearer equal to
   SENTINEL_PIPELINE_TOKEN, gives role "Pipeline" and is accepted ONLY on POST /deployments and
   GET /deployments/{id}/verification (the cd.yml gate, PL-16). Constant-time comparison everywhere.
5. Authorization: a fallback policy RequireAuthenticatedUser for all endpoints; [AllowAnonymous] only on
   /auth/login, /health, /version, and /webhooks/github (which PL-15 protects with HMAC). Policy "Approver"
   (role Approver) on EVERY POST/PUT/DELETE except login, ingest and webhooks. Viewer can read everything.
6. SignalR: put [Authorize] on IncidentHub; JwtBearerEvents.OnMessageReceived reads access_token from the query
   string for paths starting with /hubs.
7. Seed (extend PL-05's seed): approver@acme.test (Approver, name "Asha Approver") and viewer@acme.test
   (Viewer, "Victor Viewer"), password from SENTINEL_SEED_PASSWORD (dev default in .env.example only).
8. Tests:
   PL-T16: login issues a JWT for a seeded user (decode it, check role claim); wrong password = 401.
   PL-T17: enumerate EVERY endpoint from EndpointDataSource whose HTTP method is POST/PUT/PATCH/DELETE (excluding
   the anonymous/token-scheme ones); call each with a Viewer token and assert 403. Because it enumerates, any
   route added later is covered automatically. Also assert anonymous calls get 401.
9. docs/components/auth.md: users, schemes, which route accepts which token, how to get a token in PowerShell.
```

**Verify**

```powershell
$login = Invoke-RestMethod -Method Post http://localhost:8080/api/v1/auth/login -ContentType application/json -Body '{"email":"viewer@acme.test","password":"<seed password>"}'
$h = @{ Authorization = "Bearer $($login.accessToken)" }
Invoke-RestMethod http://localhost:8080/api/v1/auth/me -Headers $h
try { Invoke-RestMethod -Method Post http://localhost:8080/api/v1/projects -Headers $h -ContentType application/json -Body '{"name":"x"}' } catch { $_.Exception.Response.StatusCode }   # Forbidden
dotnet test --filter "Id=PL-T16|Id=PL-T17"
```

**Done when**

- [ ] PL-T16, PL-T17 green; hub requires a token
- [ ] Pipeline token scheme exists for PL-16
- [ ] Dev 3 has the two seeded accounts for UI-06

### PL-08 Real ITelemetryQuery: PromQL + Postgres search \[SRS + DEEP T2, T3, T4, T6\]

**Branch:** `pl/PL-08-telemetry-query` · **Time:** H17–H19 · **Refs:** FR-03, SRS 11.4, telemetry guide 4.4 · **Deep:** T2 labels, T3 p95 ceiling, T4 real Npgsql text, T6 absent traffic, T7 version label · **Tests:** CT-01..CT-03 (real), PL-T18, PL-T19 · **Done when:** contract tests pass against real Prometheus + Postgres.

```text
Read CLAUDE.md, the ITelemetryQuery XML docs, the FixtureTelemetryQuery fake, the telemetry guide 4.4, and the
deep-end cards T2, T3, T6 and T7. Task PL-08: PrometheusPostgresTelemetryQuery in
src/Sentinel.Infrastructure/Telemetry.

1. PromQlBuilder (pure, unit-testable). Logical metric names (constants in MetricNames) map to PromQL, always
   filtered by service_name="<service>" and, when given, deployment_environment="<env>" (labels exist because of
   T2). Use a 30s range for detection-style series and 1m for charts, parameterised:
   - error_rate: sum(rate(http_server_request_duration_seconds_count{...,http_response_status_code=~"5.."}[W]))
     / clamp_min(sum(rate(http_server_request_duration_seconds_count{...}[W])), 1e-9)
   - request_rate: sum(rate(http_server_request_duration_seconds_count{...}[W]))
   - request_count: sum(increase(http_server_request_duration_seconds_count{...}[W]))
   - p95_latency_ms: 1000 * histogram_quantile(0.95, sum by (le) (rate(..._bucket{...}[W])))
   - pool_in_use, pool_max, pool_usage_pct (100 * in_use / max)
   - traffic_absent: absent_over_time(http_server_request_duration_seconds_count{...}[1m]) (T6, so Dev 2 can add
     the "absent traffic" rule; document that Prometheus's up metric is useless here because it scrapes the
     Collector, not the app)
   - by_version variants grouping by service_version (T7) for before/after comparisons.
   Escape label values. Reject unknown logical names with ArgumentException listing valid ones.
2. Prometheus client: typed HttpClient (base URL Sentinel:Prometheus:BaseUrl) with
   AddStandardResilienceHandler; /api/v1/query_range with step = max(5s, window/120). Map matrix results to
   MetricPoint (ascending). NaN/Inf values are dropped. If p95 equals the highest finite bucket boundary,
   set label "saturated"="true" (T3: the value means "at least"), and document it for Dev 2's prompts.
   Prometheus unreachable -> throw TelemetryUnavailableException (so the verifier answers Inconclusive);
   unknown service -> empty list, never throw (CT-03).
3. SearchLogsAsync: SQL over TelemetryLogs by ServiceName and Timestamp window, newest first then returned in
   ascending order, limit min(limit, 200). Text filter: "BodyTsv" @@ websearch_to_tsquery('simple', @text) OR
   "Body" ILIKE '%' || @text || '%' (escape % and _). Must find "connection pool has been exhausted" (T4 real
   Npgsql message).
4. GetSlowTracesAsync: per TraceId in the window: root span (ParentSpanId null) name and duration, slowest
   child span name and duration, status; order by duration desc, limit.
5. Register as Real for Sentinel:Adapters:Telemetry.
6. Tests:
   - PL-T19 (Unit despite the SRS calling it Integration; keep Category=Integration if you prefer): exact
     expected PromQL strings for error_rate and p95 over a 5-minute window, label escaping, environment filter.
   - PL-T18 (Integration): CT-01..CT-03 contract subclass against real Prometheus + Postgres. Seed Prometheus
     deterministically by backfilling: convert fixtures/inc-1042/telemetry/metrics.json to OpenMetrics text with
     timestamps shifted so the series ends 1 minute ago, run "promtool tsdb create-blocks-from openmetrics" into
     the data dir inside a prom/prometheus Testcontainer before starting Prometheus. Seed Postgres from
     logs.json / spans.json. If backfill proves unreliable, fall back to Prometheus with
     --web.enable-remote-write-receiver and push the samples; explain which you used.
7. docs/components/telemetry-query.md: every logical metric with its PromQL, the saturation flag, absent
   traffic, error semantics (empty vs TelemetryUnavailable), and a reminder that callers should query windows
   ending 10 s in the past (telemetry guide section 7).
```

**How it works.** Dev 2's detection, verifier and agents ask for "error\_rate for payments-api in production"; they never write PromQL. That keeps every query in one tested place (PL-T19) and means a label fix (T2) or bucket fix (T3) is one change, not ten.

**Verify**

```powershell
# With PaymentsApi running under k6 load (Dev 3's tools), flip Telemetry to Real and ask the API:
curl.exe -s "http://localhost:8080/api/v1/services/<paymentsServiceId>/health" -H "Authorization: Bearer $token"
curl.exe -s "http://localhost:9090/api/v1/query?query=db_pool_connections_in_use"
dotnet test --filter "Id=PL-T18|Id=PL-T19|Id=CT-01|Id=CT-02|Id=CT-03"
```

**Done when**

- [ ] CT-01..CT-03 green on fake and real; PL-T18, PL-T19 green
- [ ] Health endpoint shows live numbers with `simulated: false`

### PL-10 Sentinel.Worker host: job queue, leases, orchestrator hosting \[SRS + DEEP O2, O4, T9, R3, R4\]

**Branch:** `pl/PL-10-worker` · **Time:** H19–H20 · **Refs:** NFR-R1, telemetry guide 15–16 · **Deep:** O2 fencing, O4 durable timers, T9 traceparent, R3 pruning, R4 wait for API · **Tests:** PL-T20, PL-T21 · **Done when:** a job resumes after the worker is killed with -9.

```text
Read CLAUDE.md, the telemetry guide sections 15-16 and deep-end O2, O4, T9, R3. Task PL-10: the job queue and
worker host. Uses the Jobs table from PL-03 and the IJobScheduler contract from J-02.

1. src/Sentinel.Infrastructure/Jobs/PostgresJobScheduler.cs implements IJobScheduler: inserts a Queued job with
   NotBefore (default now()), stores Activity.Current's W3C traceparent (T9). Enqueuing a second active job for
   the same incident is a no-op returning the existing id (partial unique index).
2. src/Sentinel.Worker/JobRunner.cs (BackgroundService), N concurrent slots (config, default 2):
   - Claim in one statement using the database clock (O4):
     UPDATE "Jobs" SET "Status"='Running', "LeasedUntil"=now()+interval '60 seconds', "LeaseOwner"=@me,
       "FencingToken"="FencingToken"+1, "Attempts"="Attempts"+1
     WHERE "Id" = (SELECT "Id" FROM "Jobs" j WHERE (j."Status"='Queued' AND j."NotBefore"<=now())
        OR (j."Status"='Running' AND j."LeasedUntil"<now())
       AND NOT EXISTS (another Running job with an unexpired lease for the same IncidentId)
       ORDER BY j."NotBefore" LIMIT 1 FOR UPDATE SKIP LOCKED)
     RETURNING *;
   - Poll every 1 s when idle (EXT: LISTEN/NOTIFY on channel sentinel_jobs to wake instantly).
   - Lease heartbeat every 20 s: UPDATE ... SET LeasedUntil=now()+60s WHERE Id=@id AND FencingToken=@token;
     0 rows = lease lost: cancel the handler's CancellationToken immediately (O2 fencing).
   - Complete/fail with the same fencing condition. Failures store LastError and retry with backoff up to
     Attempts=3, then Status=Dead and log an error.
   - Start an Activity with the stored traceparent as parent (T9).
   - Graceful shutdown: stop claiming, give running jobs 30 s, then release their leases (set LeasedUntil=now()).
3. Handlers: IJobHandler { string Kind; Task HandleAsync(JobContext ctx, CancellationToken ct); } resolved by
   Kind from DI, one scope per job. Ship:
   - "incident.run": calls IOrchestrator.StartInvestigationAsync(incidentId) (ScriptedOrchestrator today, Dev 2's
     real one later; never Task.Delay for long waits, the orchestrator schedules a new job with NotBefore).
   - "telemetry.prune": deletes TelemetryLogs/TelemetrySpans older than 6 h in batches of 5,000 with a short
     pause between batches (R3), then re-schedules itself 10 minutes later.
   - "system.heartbeat" (EXT): writes a row/metric so the dashboard shows the worker is alive.
4. Worker Program.cs: same AddSentinelAdapters + DbContext as the API; OpenTelemetry tracing/metrics export
   to the Collector with service.name sentinel-worker (EXT); waits for the API's /health/ready before claiming
   (R4: the API's migrate step must have run). Docker socket access is configured here later (PL-17), never in
   the API.
5. Tests (Integration, Testcontainers Postgres, lease 2 s and heartbeat 0.5 s via options in tests):
   - PL-T20: runner A claims a job whose handler blocks; kill A without cleanup (dispose the host abruptly,
     no lease release); runner B claims the same job after expiry and completes it; A's late completion attempt
     updates 0 rows (fencing). Also a manual "kill -9" script, see below.
   - PL-T21: two queued jobs for one incident and two runners: at no time are both Running (sample the table
     every 50 ms during the run).
   - A durable-timer test: job with NotBefore = now()+2 s is not claimed early, is claimed after.
6. scripts/kill-worker-test.ps1: starts the worker, enqueues a slow job via the API dev endpoint, waits for
   Running, Stop-Process -Force on the worker, restarts it, and shows the job finishing.
7. docs/components/worker.md: job lifecycle diagram (Queued -> Running -> Done/Failed/Dead), leases, fencing,
   timers, how Dev 2 registers a handler, how to inspect the queue with SQL.
```

**How it works.** The worker is a loop that claims one row at a time with `FOR UPDATE SKIP LOCKED`, so many workers can share one table without double-claiming. The fencing token is the guard against zombies (O2): a worker that paused past its lease can still try to save, but its token is stale and the update matches nothing. Durable timers (O4) are just jobs with a future `NotBefore`, so a restart during "wait 3 healthy minutes" loses nothing.

**Verify**

```powershell
dotnet run --project src/Sentinel.Worker
.\scripts\kill-worker-test.ps1
docker compose -f docker-compose.dev.yml exec postgres psql -U sentinel -d sentinel -c 'select "Kind","Status","Attempts","LeaseOwner","FencingToken" from "Jobs" order by "CreatedAt" desc limit 5'
dotnet test --filter "Id=PL-T20|Id=PL-T21"
```

**Done when**

- [ ] PL-T20, PL-T21 green; the kill script shows a resumed job
- [ ] Dev 2 knows how to register handlers and schedule timers

### Checkpoint C2 (H20): your part

- [ ] Bug ON in PaymentsApi → real telemetry in Prometheus and Postgres → `Telemetry=Real` → Dev 2's detection fires → investigation runs in the worker → events reach Dev 3's Investigation screen over the real hub
- [ ] If real telemetry is late, run C2 on the fixture (`Telemetry=Fake`) and repeat at C3 (SRS 17)

### PL-11 GitHub App and real IRepositoryReader \[SRS + DEEP O7\]

**Branch:** `pl/PL-11-github-app` · **Time:** H20–H22 · **Refs:** FR-02, FR-09, NFR-S1, SRS 4 (GitHub Apps) · **Deep:** O7 (webhook reachability) · **Tests:** CT-04, CT-05 (real), PL-T22, PL-T23 · **Done when:** passes CT-04/05 against the real demo repo.

**Do this by hand first (15 min).** GitHub → Settings → Developer settings → GitHub Apps → New GitHub App:

1. Name `sentinel-<your-handle>`; Homepage URL your repo URL.
2. Webhook URL: create a channel at smee.io for development (it relays GitHub webhooks to your laptop, deep-end O7) and paste its URL. Generate a long random **webhook secret** (`[Convert]::ToBase64String((1..48 | % { Get-Random -Max 256 }))`).
3. Repository permissions (NFR-S1, least privilege): **Contents: Read and write** (needed to push `sentinel/fix-*` branches; branch protection stops pushes to main), **Pull requests: Read and write**, **Actions: Read and write** (dispatch rollback.yml, read runs), **Metadata: Read**. Nothing else.
4. Subscribe to events: **Workflow run**, **Workflow job**, **Pull request**.
5. Create, then generate a **private key** (.pem). Save it outside the repo, e.g. `C:\Users\reagan\.sentinel\github-app.pem`.
6. Install the app on **only** the `sentinal-` repository. The installation id is the number at the end of the installation settings URL.
7. Put `SENTINEL_GITHUB_APP_ID`, `SENTINEL_GITHUB_INSTALLATION_ID`, `SENTINEL_GITHUB_PRIVATE_KEY_PATH`, `SENTINEL_GITHUB_WEBHOOK_SECRET` in `.env` (never in git). Confirm the app is **not** in any branch-protection bypass list.

```text
Read CLAUDE.md, FR-02, FR-09, NFR-S1, the IRepositoryReader docs and the SnapshotRepositoryReader fake.
Task PL-11 in src/Sentinel.Infrastructure/GitHub.

Assumption to state in docs: the demo app lives in this same repository under demo/PaymentsApi (SRS 1.2: one
GitHub repository). Repository rows identify owner/name/default branch/installation id; repoId in the contracts
is the Repositories.Id.

1. GitHubAppOptions (AppId, InstallationId, PrivateKeyPath or PrivateKeyPem, WebhookSecret, Owner, Repo)
   validated on start.
2. GitHubAppTokenProvider: app JWT RS256 signed with the PEM (RSA.ImportFromPem + RsaSecurityKey), claims iat =
   now-60 s, exp = now+9 min, iss = AppId. Exchange for an installation token via POST
   /app/installations/{id}/access_tokens. Cache it and refresh 5 minutes before expires_at; thread-safe with
   SemaphoreSlim; uses IClock (PL-T22).
3. GitHubClientFactory: Octokit GitHubClient with the installation token and a product header "sentinel";
   HTTP via a typed HttpClient with AddStandardResilienceHandler; honour Retry-After / x-ratelimit-reset on
   403/429.
4. OctokitRepositoryReader implements IRepositoryReader:
   - GetFileAsync(repoId, path, gitRef): contents API by ref (default branch when null); returns content + blob
     sha; 404 -> null; files > 1 MB via the blobs API.
   - GetRecentCommitsAsync(repoId, count): commits on the default branch newest first, each with changed file
     paths (fetch details with max 4 parallel calls; count capped at 30).
   - GetCommitDiffAsync(repoId, sha): the commit with Accept: application/vnd.github.diff, returned as text.
5. Register as Real for Sentinel:Adapters:Repository. POST /projects/{id}/repositories (FR-02) now verifies the
   installation can read the repo (GET /repos/{owner}/{repo}) before saving; 400 problem+json otherwise.
6. Tests:
   - PL-T22 (Integration, WireMock.Net): token requested once for many calls; with ManualClock advanced to
     expires_at - 4 min, a new token is requested; JWT has correct iss/exp.
   - PL-T23: CT-04/CT-05 subclass against the real repo. Category=GitHubLive, skipped unless
     SENTINEL_GITHUB_APP_ID is set (so CI on forks never needs secrets). Plus a WireMock replay variant with
     recorded responses in tests/Sentinel.IntegrationTests/GitHub/Recordings that runs in CI.
7. docs/components/github-app.md: the manual setup above, permissions and why each is needed, token lifecycle,
   rate limits, how to rotate the key after the event, smee.io for dev.
```

**Verify**

```powershell
$env:SENTINEL_GITHUB_APP_ID = "<id>"   # or rely on .env loading
dotnet test --filter "Id=PL-T22|Id=PL-T23|Id=CT-04|Id=CT-05"
npx smee-client --url https://smee.io/<channel> --target http://localhost:8080/api/v1/webhooks/github   # leave running in a terminal for PL-15
```

**Done when**

- [ ] CT-04, CT-05 green against the real repo (Dev 3's PaymentsApi history with the v1.4.2 commit is pushed)
- [ ] PL-T22 green; no secrets in git (`git grep -n "BEGIN RSA"` returns nothing)

### Before you sleep (H22): Day 1 handover

Ask Claude Code: "Write docs/handover/day1-pl.md: for each PL task, what is real, what is still fake and which config switch controls it, known issues, exact commands to start the stack, and tests due tomorrow." Check the Day 1 DoD from SRS 16:

- [ ] PL-01, PL-03..PL-11 merged behind green CI
- [ ] Real IIncidentStore, ITelemetryQuery, IRepositoryReader pass their contract tests and switch by config
- [ ] Day-1 tests green: CT-08..CT-14, PL-T01..PL-T23
- [ ] Handover note pushed; phone on for emergencies only

## Day 2 prompts (H26–H46): make the fix travel

Day 2 is where the demo is won or lost. Order matters: environments first (PL-13), then the pipeline that deploys into them (PL-12), then the components that make Sentinel act on GitHub (PL-17, PL-14, PL-15, PL-16, PL-18), then speed and safety (PL-19) and the demo kit (PL-20).

**Repo assumption used below (agree it with Dev 2 and Dev 3 at H26):** PaymentsApi lives in this repo under `demo/PaymentsApi` (SRS 1.2: one GitHub repository). Its workflows trigger only on `demo/PaymentsApi/**`, and Dev 2's patch guard allows only `demo/PaymentsApi/src/**` and `demo/PaymentsApi/tests/**`. If the team prefers a separate public demo repo, only paths and the App installation change.

### PL-13 Staging and production stacks, self-hosted Actions runner \[SRS + DEEP S6, S7, T1, R4\]

**Branch:** `pl/PL-13-environments` · **Time:** H26–H28 · **Refs:** FR-16, FR-17, SRS 5.3, 11.5 · **Deep:** S6 runner safety, S7 version check, T1 export interval, R4 migrate once · **Tests:** PL-T24 · **Done when:** both stacks healthy on separate ports and databases.

**Runner setup by hand (20 min), inside WSL2 Ubuntu.** A Linux runner means every workflow step is bash, the same as GitHub-hosted runners, and Docker comes from Docker Desktop's WSL integration.

```powershell
# Windows: mirrored networking so localhost inside WSL is the same as Windows localhost (ports 5101, 5201, 8080)
@"
[wsl2]
networkingMode=mirrored
memory=10GB
"@ | Set-Content $HOME\.wslconfig
wsl --shutdown
wsl -d Ubuntu-24.04
```

```bash
# Inside Ubuntu: enable systemd so the runner can run as a service
printf "[boot]\nsystemd=true\n" | sudo tee /etc/wsl.conf   # then exit and run: wsl --shutdown, and reopen
docker version          # must work via Docker Desktop's WSL integration
sudo apt-get update && sudo apt-get install -y jq curl
# GitHub repo -> Settings -> Actions -> Runners -> New self-hosted runner -> Linux x64: run the download and
# ./config.sh lines it shows, adding:  --labels sentinel-demo --name sentinel-laptop --unattended
sudo ./svc.sh install && sudo ./svc.sh start
```

```text
Read CLAUDE.md, SRS 5.3 and 11.5, and deep-end S6, S7, T1, R4. Task PL-13: the runtime environments.

1. Shared Docker network "sentinel-net" (external: true) created by scripts so every stack can reach
   otel-collector. Update docker-compose.dev.yml to attach otel-collector, prometheus and postgres to it.
2. deploy/compose.staging.yml (project name payments-staging) and deploy/compose.prod.yml
   (payments-prod), identical except names/ports/env:
   - payments-api: image ghcr.io/${GH_OWNER}/payments-api:${PAYMENTS_TAG}, ports 5101:8080 (staging) /
     5201:8080 (prod), env: ConnectionStrings__Payments to its own db, OTEL_EXPORTER_OTLP_ENDPOINT
     http://otel-collector:4318, OTEL_EXPORTER_OTLP_PROTOCOL http/protobuf, OTEL_METRIC_EXPORT_INTERVAL 5000 (T1),
     OTEL_RESOURCE_ATTRIBUTES deployment.environment=<env>,service.version=${PAYMENTS_VERSION},
     PAYMENTS_LEAK_CONNECTIONS from env (Dev 3's bug toggle name; confirm it), APP_VERSION.
     Healthcheck GET /health every 5 s; restart unless-stopped; mem_limit 512m.
   - payments-db: postgres:16-alpine with its own named volume (payments-staging-data / payments-prod-data),
     not published to the host (separate databases, PL-T24).
3. deploy/compose.sentinel.yml: the Sentinel platform for the demo: sentinel-migrate (one-shot, runs the API
   image with "migrate", R4), sentinel-api (8080, depends_on migrate completed successfully), sentinel-worker
   (depends_on api healthy; mounts /var/run/docker.sock read-only for PL-17, the ONLY service with the socket),
   sentinel-web (5173, Dev 3's image), plus postgres/prometheus/otel-collector from the dev compose via include
   or profiles. Dockerfiles: src/Sentinel.Api/Dockerfile and src/Sentinel.Worker/Dockerfile, multi-stage,
   restore with --locked-mode, runtime on mcr.microsoft.com/dotnet/aspnet:10.0 noble-chiseled (non-root),
   ARG SENTINEL_GIT_SHA baked into env.
4. deploy/deploy.sh <staging|production> <image-tag> <version>: exports env, docker compose -p ... up -d
   --wait --pull always, then polls http://localhost:<port>/version until it equals <version> (60 s timeout,
   deep-end S7: never verify an old container), prints elapsed seconds. deploy/deploy.ps1 equivalent for you.
4b. deploy/smoke.sh <staging|production>: /health 200, /version matches, and the db container is the env's own.
5. scripts/up-all.ps1: creates sentinel-net if missing, starts dev infra, staging and prod with the last
   known good tag (v1.4.1, from .env), and the Sentinel stack; then runs smoke for both.
6. docs/runbook/runner.md: WSL runner setup above, labels, how to restart it, and the S6 safety rules:
   (a) repo setting "Require approval for all external contributors"; (b) no workflow runs pull_request jobs on
   self-hosted; any job that targets runs-on [self-hosted, sentinel-demo] must be triggered by push to main,
   workflow_dispatch or environment-protected jobs; (c) if a pull_request job ever needs it, guard with
   if: github.event.pull_request.head.repo.full_name == github.repository; (d) secrets live in environments.
   Add a CI check script (scripts/check-workflows.sh, run in backend-ci) that fails if any workflow has
   on: pull_request together with runs-on containing self-hosted without that guard.
7. PL-T24 as a bats test (tests/scripts/smoke.bats) calling deploy/smoke.sh for both envs, plus
   tests/scripts/README.md on running bats in WSL.
```

**Verify**

```powershell
.\scripts\up-all.ps1
curl.exe -s http://localhost:5101/version; curl.exe -s http://localhost:5201/version
docker ps --format "table {{.Names}}\t{{.Status}}\t{{.Ports}}"
wsl -d Ubuntu-24.04 -- bats tests/scripts/smoke.bats          # PL-T24
gh api repos/reagan203/sentinal-/actions/runners --jq '.runners[] | {name,status,labels:[.labels[].name]}'
```

**Done when**

- [ ] Staging :5101 and production :5201 healthy with separate databases (PL-T24)
- [ ] Runner online with label `sentinel-demo`; S6 check script passes
- [ ] Full Sentinel stack starts with `compose.sentinel.yml`, migrations run once

### PL-12 PaymentsApi ci.yml, cd.yml and rollback.yml \[SRS + DEEP T8, S5, S7, S8, O1\]

**Branch:** `pl/PL-12-pipelines` · **Time:** H28–H31 · **Refs:** FR-15..FR-19, SRS 11.1–11.5 · **Deep:** T8 synthetic load, S5 reviewers, S7 concurrency, S8 60 s window, O1 idempotent dispatch · **Tests:** PL-T25..PL-T29 · **Done when:** PR → staging → gate → production approval → production works.

**GitHub environments by hand (10 min).** Settings → Environments:

- `staging`: no reviewers; deployment branches: `main` only.
- `production`: **Required reviewers = the Approver account** (you for now), wait timer 0, deployment branches `main` only, "Prevent self-review" off while you test alone. Environment secret `SENTINEL_TOKEN` (= `SENTINEL_PIPELINE_TOKEN`).
- `production-rollback`: no reviewers (approval happens in Sentinel, FR-19), branches `main` only, same secret.
- Repository variable `SENTINEL_URL` = `http://localhost:8080`; variable `PAYMENTS_SERVICE_ID` = the seeded service uuid.

```text
Read CLAUDE.md, SRS 11 (all), FR-15..FR-19, deep-end T8, S5, S7, S8 and O1. Task PL-12: three workflows for the
demo app, plus the gate script. PL-16 (the real gate endpoint) does not exist yet: build against a fake.

1. .github/workflows/ci.yml (name: payments-ci): on pull_request with paths demo/PaymentsApi/**; job build-test
   on ubuntu-latest (never self-hosted for PRs, S6): setup-dotnet with cache, restore --locked-mode, build,
   dotnet test for unit, integration (Testcontainers) and the regression tests, then docker build (no push) to
   prove the image builds. Upload TRX. Timeout 8 min. Add "payments-ci / build-test" to the main branch
   protection required checks (print the gh api command).
2. .github/workflows/cd.yml (name: payments-cd): on push to main with paths demo/PaymentsApi/** and
   workflow_dispatch. permissions: contents read, packages write, deployments write. Jobs:
   a) build (runs-on [self-hosted, sentinel-demo]; push-triggered so S6-safe): VERSION from
      demo/PaymentsApi/version.txt, SHORT_SHA = first 7 chars; tag payments-api:${VERSION}-${SHORT_SHA} (SRS A.4,
      immutable); docker buildx build with a local cache dir; login to ghcr.io with GITHUB_TOKEN; push. Outputs
      image_tag, version, commit_sha. Detect a Sentinel fix: the merged PR's head branch starts with
      "sentinel/fix-" (look it up with gh api commits/{sha}/pulls) -> type Fix and remediationId parsed from the
      PR body marker <!-- sentinel:remediation=<id> --> (PL-14 writes it); else type Normal.
   b) deploy-staging (environment: staging, self-hosted, concurrency: {group: deploy-staging,
      cancel-in-progress: false} per S7): deploy/deploy.sh staging; then POST $SENTINEL_URL/api/v1/deployments
      with the SRS 10.4 body (serviceId, environment, version, commitSha, imageTag, type, pipelineRunId =
      github.run_id, remediationId) using SENTINEL_TOKEN; output deployment_id.
   c) verify-staging (needs deploy-staging, self-hosted, timeout-minutes 6): FIRST start synthetic load (T8):
      k6 run demo/tools/load.js against http://localhost:5101 at 20 rps for 70 s in the background with header
      X-Synthetic: true (coordinate the script with Dev 3; fall back to a curl loop if k6 is absent); THEN
      ./deploy/sentinel-gate.sh "${{ needs.deploy-staging.outputs.deployment_id }}".
   d) production (needs verify-staging, environment: production, self-hosted, concurrency group
      deploy-production cancel-in-progress false): deploy/deploy.sh production; POST /deployments for
      production; run deploy/smoke.sh production. The required reviewer prompt appears before this job starts
      (S5: works because the repo is public).
   Write a job summary with links: image, staging verdict, production deployment id.
3. deploy/sentinel-gate.sh <deploymentId>: polls GET $SENTINEL_URL/api/v1/deployments/{id}/verification every
   5 s; Passed -> exit 0; Failed or Inconclusive -> print reason + baseline/post and exit 1; no verdict after
   300 s -> exit 1 (SRS 11.3). curl --fail-with-body --retry 3; jq for parsing; never echo the token.
   deploy/sentinel-gate.ps1 equivalent for local use.
4. .github/workflows/rollback.yml (name: payments-rollback): workflow_dispatch inputs image_tag (required),
   environment (choice: production, staging; default production), idempotency_key (required, O1),
   incident_key (optional). concurrency group rollback-${{ inputs.idempotency_key }} (a second dispatch with the
   same key queues and then no-ops); job uses environment production-rollback; first step asks Sentinel
   GET /services/{id}/deployments and exits 0 early if a Rollback with this idempotency key is already recorded;
   verifies the tag exists in GHCR (docker manifest inspect); deploy/deploy.sh; POST /deployments with type
   Rollback; smoke. PL-T29 target: /version reports the tag within 60 s.
5. Fake gate for building now: deploy/dev/fake-gate/ with WireMock mappings (wiremock/wiremock image) for
   POST /api/v1/deployments (201 with id dep-test) and GET .../verification returning Pending twice then
   Passed (WireMock scenario); a second mapping set returning Failed. scripts/fake-gate.ps1 up|pass|fail starts it
   on port 8080 when the real API is not running.
6. Version bump helper scripts/bump-payments-version.ps1 (1.4.2 -> 1.4.3 in version.txt).
7. Pipeline tests (Category=Pipeline, documented as manual-with-gh scripts in tests/pipeline/*.ps1 because they
   need real GitHub): PL-T25 open a PR that breaks a regression test, assert payments-ci fails and the PR is not
   mergeable; PL-T26 push a version bump, assert image in GHCR and a staging deployment posted; PL-T27 with
   fake-gate in fail mode, assert verify-staging fails and production never starts; PL-T28 assert the run sits in
   "waiting" with a pending_deployments entry until approved (gh api
   repos/{o}/{r}/actions/runs/{id}/pending_deployments); PL-T29 dispatch rollback with v1.4.1's tag and assert
   /version within 60 s. Each script prints PASS/FAIL and the run URL.
8. docs/components/pipelines.md: a diagram in text of build -> staging -> report -> gate (with synthetic load)
   -> reviewer -> prod -> report; env/secrets/vars table; how to approve production from the UI or gh api;
   how to roll back; timing budget per job.
```

**How it works.** The pipeline is a product feature (SRS 11): the bug arrives through it and the fix leaves through it. Three deep-end fixes are what make it actually work. Staging has no real users, so without synthetic load (T8) the verifier sees fewer than 50 requests and answers Inconclusive, stopping every fix at minute 6. Concurrency groups (S7) stop two merges from deploying out of order. The required reviewer (S5) exists only because the repo is public.

**Approving production from PowerShell (E2E-06):**

```powershell
$repo = "reagan203/sentinal-"
$run = gh run list --repo $repo --workflow payments-cd --limit 1 --json databaseId --jq '.[0].databaseId'
$envId = gh api "repos/$repo/environments/production" --jq .id
gh api -X POST "repos/$repo/actions/runs/$run/pending_deployments" -F "environment_ids[]=$envId" -f state=approved -f comment="Approved for INC-1042"
```

**Verify**

```powershell
.\scripts\fake-gate.ps1 pass
.\scripts\bump-payments-version.ps1; git commit -am "PL-12: bump PaymentsApi to 1.4.3"; git push   # via PR in practice
gh run watch
.\tests\pipeline\PL-T27.ps1; .\tests\pipeline\PL-T28.ps1; .\tests\pipeline\PL-T29.ps1
```

**Done when**

- [ ] PR → staging → gate (fake) → reviewer → production works end to end
- [ ] PL-T25..PL-T29 scripts pass and their run URLs are in the PR
- [ ] `payments-ci / build-test` is a required check on main

### PL-17 Real ISandboxRunner and IPatchWorkspace: the locked-down container \[SRS + DEEP S1, S2, S3, S4\]

**Branch:** `pl/PL-17-sandbox` · **Time:** H31–H34 · **Refs:** FR-11, NFR-S4, SRS 12 · **Deep:** S1 offline restore, S2 hostile build, S3 internal DB network, S4 socket only in worker · **Tests:** CT-06 (real), PL-T30, PL-T31, PL-T32 · **Done when:** passes CT-06; no internet; 1 GB / 2 CPU / 180 s limits; containers removed.

```text
Read CLAUDE.md, FR-11, NFR-S4, SRS 12, the ISandboxRunner and IPatchWorkspace docs, and deep-end S1-S4.
Task PL-17 in src/Sentinel.Infrastructure/Sandbox. The worker is the only process with Docker access.

1. Sandbox image deploy/sandbox/Dockerfile (built by scripts/build-sandbox-image.ps1, never by the worker):
   FROM mcr.microsoft.com/dotnet/sdk:10.0 pinned by digest; user 10001 (non-root); copy ONLY
   demo/PaymentsApi's *.sln, *.csproj, Directory.*.props and packages.lock.json files; RUN dotnet restore
   --locked-mode with NUGET_PACKAGES=/nuget (this is the only network the sandbox ever gets, at image build:
   deep-end S1); then chmod -R a-w /nuget. ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 HOME=/tmp
   NUGET_PACKAGES=/nuget. Add /sandbox/NuGet.Config whose only source is the local folder /nuget, and the fixed
   script /sandbox/run-tests.sh: cd /work/demo/PaymentsApi; dotnet restore --locked-mode --configfile
   /sandbox/NuGet.Config (offline: every package is already present); dotnet build --no-restore -c Release;
   dotnet test --no-build -c Release --logger "trx;LogFileName=results.trx" --results-directory /work/TestResults.
   Tag the image sentinel-sandbox-payments:<hash of the lock files> and write the tag to
   deploy/sandbox/current-tag.txt.
2. GitPatchWorkspace (real IPatchWorkspace): keeps a mirror clone of the repo under
   Sentinel:Sandbox:RepoCacheDir (HTTPS with the GitHub App installation token from PL-11; git fetch before each
   run), creates a git worktree at baseSha in a temp dir, runs git apply --check then git apply. Rejects (with a
   clear reason, no exception) any diff touching *.csproj, Directory.Packages.props, packages.lock.json,
   NuGet.Config, .github/, deploy/ or paths outside demo/PaymentsApi/src and demo/PaymentsApi/tests (defence in
   depth behind Dev 2's guard; S1 and S2). Handle disposal deletes the worktree. The worker image therefore uses
   mcr.microsoft.com/dotnet/aspnet:10.0 (Ubuntu, not chiseled) with git installed; update its Dockerfile.
3. DockerSandboxRunner (Docker.DotNet). Endpoint from Sentinel:Sandbox:DockerEndpoint (unix:///var/run/docker.sock
   in compose; npipe://./pipe/docker_engine when you run the worker on Windows). For each run (runId = guid):
   a) Create network sbx-<runId> with Internal = true (no route to the internet, S3).
   b) Start a throwaway postgres:16-alpine on it (alias db, tmpfs data dir, random password) and wait for
      pg_isready.
   c) Create (do not start) the sandbox container from the configured image ONLY (S4: image name and flags are
      fixed in code, never taken from the request): User 10001, NetworkMode sbx-<runId>, ReadonlyRootfs true,
      Tmpfs {/tmp: rw,size=512m}, a fresh named volume sbx-<runId>-work mounted at /work, Memory 1 GB,
      MemorySwap 1 GB, NanoCPUs 2_000_000_000, PidsLimit 512, CapDrop [ALL], SecurityOpt [no-new-privileges],
      Privileged false, no Docker socket, no host bind mounts, env ConnectionStrings__Payments pointing at db,
      labels sentinel.sandbox=true and sentinel.run=<runId>, Cmd ["/sandbox/run-tests.sh"].
   d) Upload the patched workspace into /work with ExtractArchiveToContainerAsync (a tar stream). This avoids the
      classic sibling-container trap where bind-mount paths refer to the Docker host, not the worker container.
   e) Start; wait up to the request timeout (default 180 s). On timeout kill it: Outcome Inconclusive, reason
      "timeout after 180 s".
   f) Collect stdout/stderr (cap 1 MB, pass through ISecretRedactor) and fetch /work/TestResults/results.trx with
      GetArchiveFromContainerAsync. Parse TRX (namespace
      http://microsoft.com/schemas/VisualStudio/TeamTest/2010): totals, failed test names and their first error
      line. Exit code 0 and no failures -> Passed; failures -> Failed (a result, never an exception: CT-06); build
      error -> Failed with the compiler errors in Logs.
   g) finally: remove both containers (force), the volume and the network, even on cancellation.
   A startup janitor in the worker removes anything labelled sentinel.sandbox=true older than 10 minutes.
4. Register as Real for Sentinel:Adapters:Sandbox and Sentinel:Adapters:Workspace.
5. Tests (Category=Integration, need Docker; skip with a clear message if Docker is unavailable):
   - CT-06 real subclass.
   - PL-T30: the fixture repo at v1.4.2 plus the known good diff (await using var conn) -> Passed, counts > 0,
     logs non-empty.
   - PL-T31: a diff that breaks the regression test -> Failed with that test's name parsed from TRX.
   - PL-T32: inspect the container during the run: Memory 1 GB, NanoCPUs 2e9, ReadonlyRootfs, user 10001,
     network Internal; a probe test project in the sandbox fixture tries HttpClient to https://api.nuget.org and
     must fail (so the probe test PASSES only when there is no internet); after the run, no container, volume or
     network with sentinel.run=<runId> remains.
6. docs/components/sandbox.md: threat model (S2: building untrusted code is running untrusted code), every
   Docker flag and why, the offline restore trick, the sibling-container trap, how to rebuild the image when
   PaymentsApi packages change, and the stronger option (gVisor or a VM) for after the hackathon.
```

**How it works.** The sandbox is the reason a judge can believe "it proved the fix". `--network none` would also block the throwaway database the integration tests need (S3), so each run gets its own internal-only network with one Postgres and no route out. Packages are restored once, at image build, which is the only time network exists (S1). The worker holds the Docker socket, which is effectively root on the host (S4), so the image name and flags are constants in code: even a fooled agent cannot ask for a privileged container.

**Verify**

```powershell
.\scripts\build-sandbox-image.ps1
dotnet test --filter "Id=CT-06|Id=PL-T30|Id=PL-T31|Id=PL-T32"
docker ps -a --filter "label=sentinel.sandbox=true"     # must be empty after the tests
docker network ls --filter "name=sbx-"                    # must be empty
```

**Done when**

- [ ] PL-T30..PL-T32 and CT-06 green; a run takes under 90 s (budget 180 s)
- [ ] `Sandbox=Real` and `Workspace=Real` work in the worker container
- [ ] `docs/components/sandbox.md` written (judges will ask)

### PL-14 Real IPipelineGateway: branch, PR, dispatch, run status \[SRS + DEEP O1\]

**Branch:** `pl/PL-14-pipeline-gateway` · **Time:** H34–H36 · **Refs:** FR-14, FR-15, FR-19, SRS A.3 · **Deep:** O1 idempotent side effects · **Tests:** CT-07 (real), PL-T33, PL-T34 · **Done when:** passes CT-07 against GitHub; a retry never opens a second PR.

```text
Read CLAUDE.md, FR-14, SRS A.3 (PR body template) and A.4, the IPipelineGateway docs, deep-end O1. Task PL-14:
OctokitPipelineGateway in src/Sentinel.Infrastructure/GitHub using PL-11's client factory.

1. OpenPullRequestAsync(OpenPrRequest):
   a) Record intent first: IdempotencyKeys row "pr:{incidentKey}:{attempt}" (O1). If it already holds a result,
      return that PullRequestInfo.
   b) Look up an OPEN PR with head "{owner}:sentinel/fix-{incidentKey}" (Octokit PullRequestRequest Head filter).
      If found and its head already contains this attempt's commit, return it.
   c) Build the commit with the Git Data API (no local push needed): apply the diff in a GitPatchWorkspace
      (PL-17) to get full new file contents; create blobs; create a tree on the base tree; create a commit whose
      parent is BaseSha and message "{incidentKey}: {title}" (no AI attribution lines); create or update
      refs/heads/sentinel/fix-{incidentKey} (force-update is allowed only on sentinel/fix-* refs, for retry
      attempts; assert the ref name prefix in code).
   d) Create the PR if none is open: title "Sentinel fix for {key}: {summary}", body exactly following SRS A.3
      (root cause with confidence, evidence with ids, change summary, sandbox counts, risk) plus the hidden
      marker <!-- sentinel:remediation={remediationId} --> that cd.yml reads (PL-12). Labels sentinel and
      incident:{key} (create the incident label if missing).
   e) Store the result in the IdempotencyKeys row; return Number, Url, Branch, HeadSha.
2. DispatchWorkflowAsync(workflow, inputs): requires inputs["idempotency_key"]; record intent; POST
   workflow dispatch on main. GitHub returns 204 with no run id, so find the run: list runs for that workflow
   with event=workflow_dispatch created in the last 2 minutes and match the run name. Edit
   .github/workflows/rollback.yml to add run-name: "rollback ${{ inputs.image_tag }} ${{ inputs.idempotency_key }}"
   so the match is exact. Store the run id against the key.
3. GetRunAsync(runId): GET the run and its jobs; map status queued/requested/pending/waiting/in_progress/completed
   and every conclusion (success, failure, cancelled, skipped, timed_out, action_required, neutral, stale) to the
   contract enums; a job in status waiting on environment production maps to a stage
   "Waiting for approval in GitHub" (UI-T28).
4. Register as Real for Sentinel:Adapters:Pipeline. Keep SimulatedPipelineGateway as Fake.
5. Tests (WireMock.Net emulating api.github.com):
   - PL-T33: OpenPullRequest creates branch sentinel/fix-INC-1042 and a PR whose body contains every A.3
     heading, the marker and both labels; calling it again (same attempt) makes NO create calls and returns the
     same PR (O1).
   - PL-T34: DispatchWorkflow posts the right inputs incl. idempotency_key; GetRun maps queued, in_progress,
     waiting and completed+each conclusion.
   - CT-07 real subclass on WireMock, plus a GitHubLive variant that opens and then closes a real PR.
6. docs/components/pipeline-gateway.md: the idempotency design, branch naming, PR body template, how to clean
   up test PRs and branches.
```

**Verify**

```powershell
dotnet test --filter "Id=CT-07|Id=PL-T33|Id=PL-T34"
dotnet test --filter "Category=GitHubLive"          # opens and closes a real PR on your repo
gh pr list --repo reagan203/sentinal- --label sentinel --state all --limit 5
```

**Done when**

- [ ] CT-07, PL-T33, PL-T34 green; live test opened and closed a real PR
- [ ] A second call never creates a second PR or dispatch

### PL-15 GitHub webhook receiver: HMAC, idempotent, async \[SRS + DEEP O6, O7\]

**Branch:** `pl/PL-15-webhooks` · **Time:** H36–H37 · **Refs:** FR-15, NFR-R2, SRS 12 · **Deep:** O6 order/duplicates/10 s rule, O7 reachability + polling · **Tests:** PL-T35, PL-T36, PL-T37 · **Done when:** bad signature 401; duplicate delivery ignored; UI sees job status within 2 s.

```text
Read CLAUDE.md, FR-15, NFR-R2, SRS 12 and deep-end O6, O7. Task PL-15.

1. POST /api/v1/webhooks/github in src/Sentinel.Api/Webhooks/GitHubWebhookController.cs, [AllowAnonymous]:
   a) Read the RAW body bytes (max 2 MB) before any JSON parsing. Compute HMAC-SHA256 with the webhook secret and
      compare to X-Hub-Signature-256 ("sha256=<hex>") with CryptographicOperations.FixedTimeEquals. Missing or
      wrong -> 401 problem+json and NOTHING stored (PL-T35).
   b) INSERT into WebhookDeliveries (DeliveryId = X-GitHub-Delivery, Event = X-GitHub-Event, RawBody) ON CONFLICT
      DO NOTHING. If it already existed -> 200 {"duplicate":true} and stop (PL-T36).
   c) Enqueue a "webhook.process" job (PL-10) and return 202 immediately. Never do GitHub calls or orchestrator
      work inside the request (GitHub expects a response within 10 s).
2. WebhookProcessor (job handler) for events workflow_run, workflow_job and pull_request, for workflows
   payments-ci, payments-cd and payments-rollback only:
   - Upsert PipelineRuns by (ExternalRunId, Job). Statuses are monotonic: Queued < InProgress < Completed;
     ignore any event that would move a stage backwards (O6).
   - Link to the remediation: head_branch sentinel/fix-{key} for CI runs; for cd runs, the merge commit sha
     recorded when pull_request closed+merged arrives for a sentinel/fix-* branch (add MergeCommitSha to
     Remediations with a migration).
   - On every real change publish PipelineStageChanged (pipelineRunId, workflow, job, status, url) via
     IEventPublisher (PL-T37) and call IOrchestrator.OnPipelineEventAsync with a PipelineEvent (CI completed
     success/failure, PR merged, production waiting for approval, deploy job completed).
3. Polling fallback (O7): a recurring "pipeline.poll" job every 5 s while any PipelineRun is not Completed;
   it calls IPipelineGateway.GetRunAsync and feeds the SAME processor with synthetic delivery ids
   "poll:{runId}:{job}:{status}". Webhook and poll paths therefore converge and dedupe. Config
   Sentinel:Pipeline:PollingEnabled (default true for the demo).
4. Recorded payloads: tests/Sentinel.IntegrationTests/Webhooks/Payloads/*.json (capture real ones from the smee.io
   relay for workflow_run requested/in_progress/completed, workflow_job waiting, pull_request closed merged).
5. Tests: PL-T35 bad/missing signature -> 401, zero rows in WebhookDeliveries and PipelineRuns; PL-T36 same
   delivery id twice -> processed once (one PipelineRuns row, one event); PL-T37 workflow_run completed updates
   PipelineRuns and emits PipelineStageChanged; plus out-of-order: completed then in_progress leaves Completed.
6. scripts/set-webhook-url.ps1 (EXT): given a new tunnel URL (cloudflared quick tunnel for the demo), PATCH the
   App's webhook config via /app/hook/config using the app JWT, so you never click through settings on stage.
7. docs/components/webhooks.md: signature check, dedup, 202 + async, monotonic statuses, smee for dev,
   cloudflared for demo, polling as the safety net.
```

**Verify**

```powershell
npx smee-client --url https://smee.io/<channel> --target http://localhost:8080/api/v1/webhooks/github
# Trigger any payments-ci run, then:
docker compose -f docker-compose.dev.yml exec postgres psql -U sentinel -d sentinel -c 'select "Workflow","Job","Status","Conclusion" from "PipelineRuns" order by "StartedAt" desc limit 10'
curl.exe -s -o NUL -w "%{http_code}" -X POST http://localhost:8080/api/v1/webhooks/github -H "X-Hub-Signature-256: sha256=bad" -d "{}"   # 401
dotnet test --filter "Id=PL-T35|Id=PL-T36|Id=PL-T37"
```

**Done when**

- [ ] PL-T35..PL-T37 green; out-of-order test green
- [ ] With smee stopped, polling still moves the pipeline view within 5 s

### PL-16 Deployments API, gate endpoint and sentinel-gate.sh \[SRS + DEEP S7, S8, T7\]

**Branch:** `pl/PL-16-deployments-gate` · **Time:** H37–H38 · **Refs:** FR-04, FR-16, SRS 10.4, 11.3 · **Deep:** S7 version check, S8 60 s window, T7 warm-up · **Tests:** PL-T38, CT-13 · **Done when:** the pipeline waits on the gate and exits 0/1 by verdict.

```text
Read CLAUDE.md, FR-04, FR-16, SRS 10.4 and 11.3, the IDeploymentVerifier contract, and deep-end S7, S8, T7.
Task PL-16: replace the WireMock fake gate from PL-12 with the real endpoints.

1. DeploymentsController:
   - POST /api/v1/deployments (PipelineToken or Approver): body exactly SRS 10.4. Validate: serviceId is the
     slug "payments-api" or the service uuid; environment staging|production; commitSha 7-40 hex; type
     Normal|Fix|Rollback; imageTag contains the version. Idempotent on (pipelineRunId, environment): a repeat
     returns 200 with the same body. Persist Deployments (Status Succeeded, TriggeredBy "github-actions",
     StartedAt/FinishedAt). Return 201 {id, verificationUrl}.
     Events: when remediationId is present, publish DeploymentRecorded on that incident through IEventPublisher;
     always broadcast a lightweight DeploymentRecorded to the "overview" group (not persisted, because
     IncidentEvents needs an incident) so the Deployments screen refreshes. Then call
     IOrchestrator.OnDeploymentAsync(deploymentId) (Dev 2's verifier, recovery and guard start from here).
   - GET /api/v1/deployments/{id}/verification (PipelineToken or any user): calls IDeploymentVerifier.VerifyAsync
     and returns { result: Pending|Passed|Failed|Inconclusive, baseline{}, post{}, reason } exactly as 10.4.
     Persist each non-Pending verdict once into DeploymentVerifications and serve it from there afterwards
     (verdicts never flip).
   - GET /services/{id}/deployments (filters environment, type, verified=true), GET /deployments/{id},
     GET /environments (each env with current version, image tag, last verdict, healthy flag).
2. Until Dev 2's AI-12 lands, Sentinel:Adapters:Verifier = Fake uses ConfigurableVerifier; add config
   Sentinel:FakeVerifier:Result (Passed|Failed|Inconclusive) and :PendingSeconds (default 20) so you can drive
   PL-T27 and PL-T38 for real.
3. Agree with Dev 2 and document (S8/T7): post-deploy window = 60 s, starting when /version on the target
   equals the deployed version plus a 10 s warm-up; baseline = the 60 s before the deploy; series split by
   service_version. NFR-P5 becomes <= 4 min for staging + gate + production.
4. Delete the WireMock fake gate from PL-12 (keep scripts/fake-gate.ps1 only as an offline fallback, documented).
5. Tests: PL-T38 (Integration): POST /deployments links version, commit sha and environment and is idempotent;
   then run deploy/sentinel-gate.sh with bash against the test server for Passed (exit 0), Failed (exit 1),
   Inconclusive (exit 1) and never-decides (exit 1 after a shortened timeout via env GATE_TIMEOUT_SECONDS). Use
   WebApplicationFactory.UseKestrel() so the script can reach a real port; skip on Windows if bash is missing,
   it always runs in CI on ubuntu-latest. CT-13 real path (Pending before the window).
6. Update docs/components/pipelines.md with the real gate and the timing rules.
```

**Verify**

```powershell
$env:Sentinel__FakeVerifier__Result = "Failed"; dotnet run --project src/Sentinel.Api
.\deploy\sentinel-gate.ps1 <deploymentId>; $LASTEXITCODE      # 1
dotnet test --filter "Id=PL-T38|Id=CT-13"
# Then a real cd.yml run: staging waits at verify-staging until the verdict, production waits for you
```

**Done when**

- [ ] PL-T38, CT-13 green; cd.yml gate uses the real endpoint
- [ ] Verdict persisted once; never flips

### PL-18 Remediation, approval, pipeline and rollback write endpoints \[SRS\]

**Branch:** `pl/PL-18-write-endpoints` · **Time:** H38–H39 · **Refs:** FR-13, FR-19, SRS 6 invariants, 12 · **Deep:** O1 (rollback dispatch key) · **Tests:** PL-T39, PL-T40, CT-12 · **Done when:** every approval guard returns 409 when the state is wrong.

```text
Read CLAUDE.md, FR-13, FR-19, SRS 6 (safety invariants) and 12. Task PL-18: the remaining write routes. All are
Approver-only (PL-06) and all state checks are server-side, never trusted from the UI.

1. POST /incidents (manual create: service, title, severity; Detected state; fingerprint) and
   POST /incidents/{id}/investigate (enqueue "incident.run"; idempotent per incident: CT-12 at the API level, a
   second call returns 202 with the same job id), POST /incidents/{id}/close (only from Resolved, Escalated,
   NeedsHumanInvestigation; else 409).
2. POST /remediations/{id}/approve:
   - 409 problem+json (type https://sentinel.dev/problems/invalid-state, include currentState) unless ALL hold:
     incident is AwaitingApproval; this remediation is the latest attempt; its latest ValidationRun Outcome is
     Passed (SRS invariant: no path to Approved without ValidationCompleted = Passed).
   - 409 if any Approval already exists for this remediation (PL-T40). Enforce with a unique index on
     Approvals(RemediationId) plus the Incidents xmin check in one transaction, so a double click or two
     approvers racing still produce exactly one approval.
   - Insert Approval (Decision Approved, UserId from the token), publish ApprovalRecorded, call
     IOrchestrator.OnApprovalAsync(remediationId, Approved). 200 with the approval.
   - EXT: honour an Idempotency-Key header (same key within 10 minutes returns the first response), which makes
     UI-T26's double click harmless even before the 409.
3. POST /remediations/{id}/reject {reason}: reason required, trimmed length >= 10, else 400 with a field error
   (PL-T39); same state guard as approve; Decision Rejected; OnApprovalAsync(..., Rejected).
4. GET /remediations/{id}/pipeline: the PR (number, url, branch) and PipelineRuns for this remediation, ordered.
5. POST /services/{id}/rollback (propose, FR-19): target = the most recent deployment in that environment whose
   DeploymentVerifications result is Passed and whose version differs from the current one; if none -> 409
   "no verified version to roll back to" (never an unverified target). Creates a Remediation of Kind Rollback with
   the target, publishes ApprovalRequired (rollbackId). Does NOT dispatch.
6. POST /rollbacks/{id}/approve: same guard style (Approver, still proposed, not already approved); dispatch
   rollback.yml through IPipelineGateway with inputs image_tag, environment, incident_key and idempotency_key
   "rollback:{rollbackId}" (O1: a retry or double click never starts two rollbacks); publish RollbackTriggered;
   call OnApprovalAsync. 202.
7. Tests: PL-T39 approve returns 409 in each wrong state (table-driven over Validating, ValidationFailed,
   AwaitingApproval-with-Failed-validation, Approved) and reject without reason returns 400; PL-T40 two parallel
   approves -> one 200, one 409, one Approvals row; a rollback test that never targets an unverified version.
8. Empty tests/Sentinel.ContractTests/ct14-pending.json: CT-14 must now pass with every one of the 42 routes.
9. docs/components/api.md: a table of every write route, its role, its guards and its 409 reasons.
```

**Verify**

```powershell
dotnet test --filter "Id=PL-T39|Id=PL-T40|Id=CT-12|Id=CT-14"
Get-Content tests/Sentinel.ContractTests/ct14-pending.json     # {}
```

**Done when**

- [ ] PL-T39, PL-T40, CT-14 green with zero pending routes
- [ ] Dev 3 confirms the Remediation and Deployments screens work against these routes

### PL-19 Hardening: redaction, rate limits, budgets, pipeline speed \[SRS + DEEP S8, A4\]

**Branch:** `pl/PL-19-hardening` · **Time:** H39–H42 · **Refs:** NFR-S1..S4, NFR-P5, SRS 12, 20 · **Deep:** S8 (≤ 4 min), A4 (injection hides everywhere) · **Tests:** PL-T41, PL-T42 (and PL-T38..T40 stay green) · **Done when:** PL-T38..T42 green.

```text
Read CLAUDE.md, NFR-S1..S4, NFR-P5, SRS 12 and 20, deep-end S8 and A4. Task PL-19: make it safe and fast.

1. Secrets (NFR-S3, "redaction tested"):
   - Expose ISecretRedactor to Dev 2 for prompt inputs (logs, code, commit messages, CI output, test names: A4).
   - A canary test: plant SENTINEL_CANARY=ghp_canary0000000000000000000000000000 in a PaymentsApi log line, a
     commit message fixture and a sandbox test output; run the backend E2E on fakes; then scan TelemetryLogs,
     Evidence.Content, AgentRuns.Input/Output, ValidationRuns.Logs and the API's own log output: zero hits.
   - Startup check: refuse to start in Demo/Production if any secret option still has its .env.example value.
2. Rate limits (PL-T41): AddRateLimiter, fixed window 30 requests/min per client IP, 429 problem+json with
   Retry-After, on /auth/login. For /webhooks/github note the trap: real GitHub bursts (one cd run sends 20+
   workflow_job events, and through a tunnel they all share one client IP) would exceed 30/min and drop real
   deliveries. So apply the 30/min limit to requests that FAIL signature verification (partitioned limiter
   checked inside the webhook controller after HMAC), and a generous 600/min to valid ones. Document this as a
   deliberate refinement of PL-T41's wording and tell the team. PL-T41 sends 31 bad-signature requests and 31
   logins and expects 429 on the 31st.
3. Budgets and limits (platform side): Kestrel MaxRequestBodySize 8 MB (ingest) / 1 MB elsewhere; HttpClient
   timeouts (GitHub 30 s, Prometheus 10 s); EF command timeout 30 s; job max attempts 3; sandbox 180 s; gate
   300 s; SignalR MaximumReceiveMessageSize 32 KB. CORS: only http://localhost:5173 (+ the tunnel origin by
   config). Security headers (nosniff, frame-ancestors none, referrer-policy) on the API.
4. Pipeline speed (NFR-P5 revised to <= 4 min by S8; aim for < 3): on the self-hosted runner keep a local
   buildx cache dir and NuGet cache; pre-pull base images (scripts/warm.ps1); use docker compose up --wait with
   tight healthchecks (interval 2 s); start the T8 synthetic load the moment staging is healthy; shorten every
   sleep; measure each job. scripts/measure-pipeline.ps1 prints per-job durations from gh run view --json jobs
   for the last N payments-cd runs.
5. CI additions: dotnet list package --vulnerable --include-transitive fails on High/Critical (EXT); flip the
   COVERAGE_ENFORCE variable to true at C3 if coverage is >= 70% on Application and Agents.
6. Tests: PL-T41 as above; PL-T42 (Performance, manual script tests/pipeline/PL-T42.ps1): three consecutive
   cd runs (bump version, merge, auto-approve production via gh api as soon as the pending deployment appears),
   each staging + gate + production under 4 min; prints a table and PASS/FAIL.
7. docs/security.md: the SRS 12 table with how each control is implemented and which test proves it, plus the
   token rotation list for after the event.
```

**Verify**

```powershell
dotnet test --filter "Id=PL-T38|Id=PL-T39|Id=PL-T40|Id=PL-T41"
.\tests\pipeline\PL-T42.ps1        # 3 runs, each < 4 min
.\scripts\measure-pipeline.ps1 -Last 3
```

**Done when**

- [ ] PL-T38..PL-T42 green; canary scan finds nothing
- [ ] Pipeline under 4 min three times in a row (record the run URLs)

### Checkpoint C3 (H40): full loop on real parts

- [ ] Bug → detect → diagnose → patch → **real sandbox** → approve → **real PR** → CI → **staging gate** → **GitHub prod approval** → Resolved, once
- [ ] Rollback path once (E2E-08 with Dev 2)
- [ ] Any late real component stays Fake and is labelled "simulated" on screen (SRS 17)
- [ ] E2E-05 (approved fix deploys staging, gate Passed) and E2E-06 (prod approval via `gh api`, incident Resolved) green

### PL-20 Demo infrastructure: reset, warm caches, failover laptop \[SRS + DEEP R3\]

**Branch:** `pl/PL-20-demo-infra` · **Time:** H42–H46 · **Refs:** NFR-P8, SRS 18, 19, 20 · **Deep:** R3 (TRUNCATE on reset) · **Tests:** PL-T43 · **Done when:** reset to a clean state in under 90 s, three times in a row.

```text
Read CLAUDE.md, SRS 18-20 (definition of done, demo script, risks) and deep-end R3. Task PL-20: make the demo
repeatable.

Key design (state it in the runbook): main is never rewritten (branch protection forbids force-push). Each
rehearsal moves forward: the demo ships the bug as a NEW PR from demo/tools/bug.patch on top of current main
(version bump), Sentinel's fix PR fixes it, so main ends healthy each time. Reset therefore never touches git
history; it restores runtime state.

1. scripts/demo-ship-bug.ps1: branch demo/ship-<timestamp> from main, apply demo/tools/bug.patch (coordinate
   with Dev 3; it reintroduces the leak in ProcessPaymentAsync), bump version, open the PR titled like a
   harmless change ("Refactor payment persistence"), wait for payments-ci, merge with squash. Prints the cd run URL.
2. scripts/demo-reset.ps1 and scripts/demo-reset.sh (same steps), target < 90 s, each step timed:
   a) stop k6 and set the bug toggle off (Dev 3's demo/tools scripts);
   b) close every open PR labelled sentinel and delete its sentinel/fix-* branch (gh pr close --delete-branch);
      cancel in-progress payments-cd runs;
   c) Sentinel DB: TRUNCATE (RESTART IDENTITY CASCADE) incidents and everything hanging off them, Jobs,
      WebhookDeliveries, IdempotencyKeys, PipelineRuns, TelemetryLogs, TelemetrySpans (R3: truncate, never mass
      DELETE); keep Users, Projects, Services, Environments, Repositories, DetectionRules and Deployments history
      (verified rollback targets); re-run seed;
   d) ensure staging and production run the latest healthy tag (deploy.sh with the tag from the last Passed
      production deployment) and pass smoke;
   e) restart the worker; wait for /health/ready on API and worker;
   f) EXT: delete the old incident's Prometheus series via the admin API (requires --web.enable-admin-api on the
      demo Prometheus only) so the Overview chart starts flat;
   g) print a GREEN/RED readiness table: API, worker, web, Prometheus targets, Collector, staging, production,
      runner online, GitHub App token, webhook path (tunnel or polling), LLM provider reachable (ask Dev 2's
      health endpoint), sandbox image present.
3. scripts/warm.ps1: pre-pull every image used in compose and the sandbox, build the sandbox image if the tag
   changed, run one sandbox dry run, hit each API route once to JIT, refresh the repo mirror.
4. Failover laptop: scripts/failover-setup.ps1 for the second machine: clones the repo, checks tools, pulls
   images from GHCR, expects a .env delivered out of band (never through git or chat), registers a second
   runner with label sentinel-demo-failover (stopped by default). docs/runbook.md "Switch to failover": stop the
   primary runner, start the failover runner, change the cd.yml runs-on label via the repo variable
   RUNNER_LABEL (make runs-on read ${{ vars.RUNNER_LABEL }}), set-webhook-url.ps1 to the new tunnel.
5. Fixture mode (third fallback, SRS 19): appsettings.Fixture.json sets every adapter to Fake and the LLM to
   Replay; scripts/demo-fixture.ps1 starts it and the UI shows "simulated".
6. PL-T43 (Smoke): tests/scripts/reset.bats runs demo-reset.sh three times, asserts each < 90 s, both envs on
   the expected version, zero incidents.
7. docs/runbook.md (SRS Day-2 DoD): start from cold, warm, reset, ship the bug, approve production, roll back,
   failover, fixture mode, who says what in the demo script (SRS 19, Dev 1 lines at 0:30, 5:00, 5:45), and the
   tokens to rotate after the event (GitHub App private key, webhook secret, JWT key, pipeline token, collector
   token, LLM keys, GHCR packages visibility).
```

**Verify**

```powershell
1..3 | % { Measure-Command { .\scripts\demo-reset.ps1 } | Select-Object TotalSeconds }   # each < 90
wsl -d Ubuntu-24.04 -- bats tests/scripts/reset.bats                                         # PL-T43
.\scripts\warm.ps1
```

**Done when**

- [ ] Reset < 90 s three times in a row (PL-T43); readiness table all green
- [ ] Failover laptop tested once end to end; fixture mode starts
- [ ] `docs/runbook.md` complete

### Checkpoints C4 (H43) and C5 (H46)

- [ ] **C4 feature freeze:** no new features, only fixes, tests, polish; main green. Cut \[EXT\] items first, then the SRS cut list in order (deployment guard, rollback execution, ...)
- [ ] **C5 demo ready:** 3 timed dry runs under 8 min; backup video on two laptops (Dev 3); reset < 90 s
- [ ] Day-2 DoD (SRS 16): PL-12..PL-20 merged; tests PL-T24..PL-T43, E2E-05, E2E-06 green; `docs/runbook.md` done
- [ ] Release DoD (SRS 18): no production change possible without approval (PL-T28); `.env` files not in git; rotation plan written

## Expanded scope: PL-02 and extras \[EXT\]

These strengthen your part and make good demo material, but none is in the SRS. Do each slice only when the SRS task next to it is done and you are on time. If you are behind at any checkpoint, cut from the bottom of this table first.

| Slice | Build it with | Time | Value | Cut order |
| --- | --- | --- | --- | --- |
| A. `scripts/dev.ps1` + `Makefile` for WSL users (up, down, reset, migrate, seed, test, logs, wait) | J-06 | 30 min | Every teammate runs the same commands | Keep |
| B. Health checks: `/health/live`, `/health/ready` (Postgres, Prometheus, Collector, GitHub token, Docker for the worker) | PL-05 | 30 min | PL-10 and PL-20 rely on `/health/ready` | Keep |
| C. Seed history: 5 past resolved incidents with timelines and reports | PL-06 | 30 min | Dev 3's History screen looks real | 5th |
| D. Sentinel self-observability: OTel on API and worker, platform metrics, 2 provisioned Grafana dashboards | after PL-10 | 60 min | "Sentinel watches itself" answer for judges | 3rd |
| E. Component docs + ADRs | every task, 10 min | ongoing | Judges and teammates read the why | 4th (keep ADR 0005) |
| F. Bruno API collection | PL-05 | 20 min | Fast manual testing | 2nd |
| G. gitleaks + vulnerable-package CI checks | PL-01 / PL-19 | 20 min | Secret hygiene (SRS 20 risk) | 1st |

### PL-02 prompt: developer experience and self-observability (slices B and D)

**Branch:** `pl/PL-02-dx-observability` · **Time:** 90 min total, split across the gaps above

```text
Read CLAUDE.md. Task PL-02 (expanded scope, beyond the SRS: keep it small and never block SRS tasks).

Slice B, health checks:
- Sentinel.Api: AddHealthChecks with tags. /health/live (process up, no dependencies) and /health/ready
  (Postgres SELECT 1, Prometheus /-/ready, Collector :13133, GitHub installation token obtainable when
  Repository=Real). JSON response writer listing each check, status and duration. Keep /health as an alias of
  live for the SRS.
- Sentinel.Worker: a minimal Kestrel endpoint on :8081 exposing the same /health/live and /health/ready
  (Postgres, Docker daemon ping when Sandbox=Real, last job-claim loop tick < 10 s ago).
- Compose healthchecks use /health/ready; depends_on uses condition: service_healthy.
Slice D, self-observability:
- OpenTelemetry in API and worker: service.name sentinel-api / sentinel-worker, ASP.NET Core, HttpClient,
  Npgsql/EF instrumentation, OTLP exporter to the Collector, metric export interval 5 s. Traces and metrics only;
  logs stay local (the Collector filter from PL-07 prevents an ingest loop).
- Custom meter "Sentinel.Platform" with bounded labels only: sentinel_jobs_queued (gauge), sentinel_job_duration
  (histogram, label kind), sentinel_webhook_deliveries_total (counter, label result: accepted|duplicate|
  bad_signature), sentinel_sandbox_runs_total (label outcome), sentinel_gate_verdicts_total (label result),
  sentinel_events_published_total (label type), sentinel_incidents_open (gauge from an in-memory value refreshed by
  a job, never a DB query inside the callback: deep-end T11).
- deploy/grafana/provisioning: Prometheus datasource and two dashboards as JSON: "Sentinel platform" (job queue,
  webhook results, sandbox outcomes and durations, gate verdicts, API p95 and errors) and "PaymentsApi golden
  signals" (error rate, p95, pool usage, request rate by environment and version). Grafana runs under the compose
  profile "observability".
- docs/components/observability.md with screenshots placeholders and the PromQL behind each panel.
Build warning-free; add tests for the health JSON shape and that no metric uses an unbounded label.
```

## Architecture decision records

Write these in `docs/adr/` as you make the decisions (MADR format: context, decision, consequences, alternatives). They take 5 minutes each with Claude Code and are the fastest way to show judges engineering judgement.

| ADR | Decision | Written at |
| --- | --- | --- |
| 0001 | Modular monolith (one API, one worker) instead of microservices | J-01 |
| 0002 | Postgres job queue with leases and fencing instead of RabbitMQ/Hangfire | PL-10 |
| 0003 | Transactional outbox shape: IncidentEvents + LastSequence; SignalR as notification only | PL-09 |
| 0004 | Metrics in Prometheus, logs and traces in Postgres (no Loki/Jaeger in 48 h) | PL-07 |
| 0005 | Production gate: public repo + GitHub Environment reviewers (decided 4 Dec 2026) | Step 0 |
| 0006 | Sandbox: internal network + throwaway DB, offline restore, socket only in the worker | PL-17 |
| 0007 | Webhook ingress: smee/cloudflared tunnel plus 5 s polling fallback | PL-15 |
| 0008 | Self-hosted runner in WSL2, never for pull\_request jobs | PL-13 |
| 0009 | Migrations run once by a dedicated migrate step | PL-03 |
| 0010 | Rollback approval in Sentinel, dispatched to a reviewer-free `production-rollback` environment | PL-12 |

Prompt to use: "Write docs/adr/000N-\<slug>.md in MADR format for the decision we just implemented in \<task>. Include the deep-end reference, the alternatives we rejected and why, and the consequences for Dev 2 and Dev 3. Keep it under one page."

## Working with Dev 2 and Dev 3

### What you hand over, and when

| When | To | What | How they use it |
| --- | --- | --- | --- |
| H4 (C0) | Both | Contracts, fakes, dev compose, `openapi.yaml`, adapter switch | Build everything on fakes from H4 |
| H9 | Dev 2 | Real IIncidentStore (`Store=Real`) | Orchestrator runs on Postgres |
| H12 (C1) | Both | Telemetry pipeline live | Dev 3 sees PaymentsApi metrics; Dev 2 sees real logs |
| H14 | Dev 3 | Real hub + `docs/components/realtime.md` + dev replay endpoint | Live Investigation screen over real SignalR |
| H16–H17 | Dev 3 | Real read API + seeded logins | Switch screens from MSW to the API |
| H19 | Dev 2 | Real ITelemetryQuery (`Telemetry=Real`) | Detection and investigation on live data |
| H20 (C2) | Dev 2 | Worker + IJobScheduler + handler registration | Orchestrator hosted, durable timers |
| H22 | Dev 2 | Real IRepositoryReader | Code analysis on the real repo |
| H34 | Dev 2 | Real sandbox + workspace | Validation on real containers |
| H36–H39 | Both | Real PR/dispatch, webhooks, gate, write routes | Full loop at C3 |
| H46 | Both | Reset, warm, runbook | Dry runs and demo |

### What you need from them

| From | What | Needed by | If late |
| --- | --- | --- | --- |
| Dev 3 | PaymentsApi pushed with 3-commit history (v1.4.1 good, v1.4.2 bug) | H20 (PL-11) | CT-04/05 run on the fixture snapshot |
| Dev 3 | PaymentsApi Dockerfile + `/health` + `/version` + bug toggle env name + OTel export 5 s (T1) + buckets to 60 s (T3) | H26 (PL-13) | Build a minimal image yourself from the fixture repo |
| Dev 3 | `demo/tools/load.js` with an `X-Synthetic` header option; `bug.patch` | H28 / H42 | curl loop for T8; write the patch from SRS A.2 |
| Dev 2 | IJobScheduler usage, `incident.run` handler expectations | H19 | ScriptedOrchestrator keeps the worker demo-able |
| Dev 2 | Real IDeploymentVerifier (AI-12) using the 60 s window (S8) | H35 | ConfigurableVerifier, labelled simulated |
| Dev 2 | IOrchestrator handling OnApproval / OnPipelineEvent / OnDeployment | H38 | ScriptedOrchestrator for the pipeline demo |

### Questions to settle with the team at C0

1. **One repo or two?** This playbook assumes PaymentsApi lives in this repo (SRS 1.2). Dev 2's patch path allowlist must then be `demo/PaymentsApi/src/**` and `demo/PaymentsApi/tests/**`, not `src/` and `tests/` as FR-10 literally says.
2. **IJobScheduler** and the three extra tables (Jobs, WebhookDeliveries, IdempotencyKeys) are additions to the frozen contracts and schema. Approve them in the J-02 PR.
3. **NFR-P5 becomes ≤ 4 min** and the verifier window becomes 60 s (deep-end S8). PL-T42 and AI-12 change together.
4. **PL-T41 wording:** the webhook rate limit applies to failed-signature requests, so real GitHub bursts are never dropped (PL-19).
5. **Fixture text:** the pool-timeout log line uses Npgsql's real message (T4) everywhere, including Dev 2's prompts and tests.

## Risks on your side and what to do

| Risk | Early sign | Response |
| --- | --- | --- |
| Docker Desktop runs out of memory with every stack up | containers restart, OOMKilled in `docker inspect` | `.wslconfig` memory 10–12 GB; stop Grafana; lower Prometheus retention |
| WSL networking: runner cannot reach `localhost:5101` | gate step times out | `networkingMode=mirrored`; fallback: use `host.docker.internal` in workflow vars |
| Webhooks do not arrive (venue Wi-Fi, tunnel down) | pipeline view stuck on CIRunning | polling fallback (PL-15) is on by default; `set-webhook-url.ps1` for a new tunnel |
| GitHub or GHCR outage | pushes or pulls fail | deploy the locally built image tag; worst case fixture mode, labelled simulated |
| Runner goes offline mid-demo | jobs stuck "Queued" | `sudo ./svc.sh start` in WSL; failover runner label via `RUNNER_LABEL` |
| Pipeline slower than 4 min | PL-T42 fails | warm.ps1 before the demo; pre-pulled images; approve production with the gh api one-liner instantly |
| A secret lands in git | push protection blocks or gitleaks fails | rotate it immediately (runbook list), then rewrite only your unmerged branch |

## Sources

- Sentinel SRS & Team Feature Log v1.0, Features guide, Telemetry & Orchestration guide, and both Deep End editions (28 Nov 2026), in `docs/srs/`
- [GitHub Docs: managing environments for deployment](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments) (required reviewers availability by plan)
- [Claude Code settings](https://code.claude.com/docs/en/settings) (`attribution` and `includeCoAuthoredBy`)
- [.NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
