# Day 2 handover: Dev 1 (Platform & DevOps)

Date: 5 Dec 2026. Everything below is squash-merged into local `main`, one commit per task, on top of Day 1
([day1-pl.md](day1-pl.md)). **Nothing has been pushed yet**: GitHub access from this laptop is still not set up
([manual-steps.md](manual-steps.md) §1).

| Commit | Task |
|---|---|
| `f625e7d` | PL-13 container images, staging and production stacks, deploy and smoke scripts |
| `a456183` | PL-12 PaymentsApi `ci.yml`, `cd.yml` and `rollback.yml` with the Sentinel gate |
| `e2b9cf2` | PL-17 Docker sandbox runner and git patch workspace |
| `bf21f60` | PL-15 GitHub webhook receiver, pipeline processor and polling fallback |
| `4824544` | PL-16 deployments API, gate verdict endpoint and simulated verifier |
| `23345b0` | PL-14 GitHub pipeline gateway: idempotent PRs and dispatches |
| `27a4f75` | PL-18 incident, approval, pipeline and rollback write endpoints |
| `79fd654` | PL-19 rate limits, request budgets, startup secret check, canary scan |
| `d456dce` | PL-20 demo reset, warm-up, ship-bug, failover and fixture mode |
| `83bfee9` | PL-02 [EXT] health checks, platform metrics, Grafana dashboards |
| `682f51a` | PL-11 real repository reader, FR-02 access check, GitHub rate limits |
| `f5e5dd4` | PL-02 [EXT] seeded incident history (INC-1037..1041) and Makefile |
| (latest) | PL-20 demo reset waits for API and worker readiness |

**PL-11 code is done** (real `IRepositoryReader`, FR-02 access check, PL-T22/PL-T23, CT-04/CT-05 on a WireMock
GitHub). Only its live checks are left; they need the GitHub App (manual-steps §7, steps 12 and 13).
**PL-02 (EXT)** slices B and D are done (docs/components/observability.md).

## Real vs fake now

| Adapter | Real implementation | Contract tests on real | Default | Demo |
|---|---|---|---|---|
| Store, Events | EF store, persisted events + SignalR | CT-08, CT-10 | Fake | **Real** |
| Telemetry | Prometheus + Postgres (PL-08) | CT-01..03 | Fake | Fake (flip once live PaymentsApi checks pass) |
| Repository | `GitHubRepositoryReader` (PL-11) | CT-04/05 against a WireMock GitHub; live test opt-in | Fake | Fake; `deploy/compose.github.yml` overlay = Real |
| Workspace / Sandbox | `GitPatchWorkspace`, `DockerSandboxRunner` (PL-17) | CT-06 on real (needs Docker) | Fake | Fake; `SANDBOX_ADAPTER=Real` after building the image |
| Pipeline | `GitHubPipelineGateway` (PL-14) | CT-07 against a WireMock GitHub; live test opt-in | Fake | Fake; `deploy/compose.github.yml` overlay = Real |
| Verifier | `SimulatedDeploymentVerifier` (fake, database-backed); real is Dev 2's AI-12 | CT-13 | Fake | Fake |
| Llm / Orchestrator | Dev 2's `IncidentOrchestrator` and agents (AI-01..03, merged in PR #1) | Agent suite; worker smoke on Postgres runs Detected -> Resolved with the simulated pipeline | Fake | Fake; `deploy/compose.ai.yml` overlay = Real orchestrator with the replay LLM (`SENTINEL_LLM_ADAPTER=Real` + a vendor key for a live model) |

**Real orchestrator on Postgres (PL-10 follow-up).** The first run of Dev 2's orchestrator on the EF store found three
platform bugs, now fixed: the concurrency token was `xmin`, which the event publisher's `LastSequence` bump also
changes, so every investigation died on "modified by another writer" (now an explicit `Incidents.Version` column);
evidence added on a later save was sent as an UPDATE; and the approve endpoint set the code patch's status itself, so
the orchestrator refused every approval (the orchestrator owns that status; rollbacks keep it in the endpoint).
Fake pipeline (PL-14 follow-up): the worker now simulates CI, the merge, staging, the gate, production and rollbacks
as jobs (`SimulatedDeliveryHandler`, see [pipelines.md](../components/pipelines.md#simulated-delivery-pipeline--fake)), so a
fake-mode incident runs to Resolved in about 90 s. That run also fixed `EfDeploymentCatalog`, whose query could not be
translated, so every `deployment.recorded` job had failed.
With Pipeline = Real the same steps come from GitHub webhooks or polling instead.

## What each task gives the team

- **PL-12/13:** `payments-ci` on GitHub-hosted runners; `payments-cd` on the self-hosted runner (build, staging,
  `verify-staging` gate, production behind the Environment reviewer); `rollback.yml` to `production-rollback`.
  Both stacks run side by side (5101 / 5201), each with its own database. Docs: components/pipelines.md,
  deploy/README.md.
- **PL-17:** sandbox = internal network + throwaway Postgres, non-root, read-only rootfs, 1 GB / 2 CPU / 180 s, no
  socket. Docs: components/sandbox.md.
- **PL-15:** `POST /api/v1/webhooks/github`: HMAC, stored and queued in one transaction, processed by the worker;
  5 s polling fallback. Docs: components/webhooks.md.
- **PL-16:** `POST /api/v1/deployments` (pipeline token), `GET …/verification` (gate verdict, stored once),
  `sentinel-gate.sh/.ps1`. Docs: components/pipelines.md.
- **PL-14:** fix branch + PR through the Git Data API, idempotent per (incident, base, diff); workflow dispatch
  idempotent per key; run status mapping. Docs: components/pipeline-gateway.md.
- **PL-18:** create/investigate/close incidents, approve/reject remediations (server-side state guards, one
  decision per remediation, Idempotency-Key replay), pipeline view, rollback propose/approve (only verified
  targets). CT-14 has no pending routes left. Docs: components/api.md, Bruno requests in docs/api/bruno.
- **PL-19:** 30/min login limit, webhook limit only on failed signatures, 1 MB body cap, CORS for :5173, security
  headers, startup refusal of `.env.example` secrets in Demo/Production, canary scan of every text column, CI
  vulnerable-package check, pipeline measurement scripts. Docs: docs/security.md.
- **PL-20:** `demo-reset.ps1/.sh` (< 90 s, readiness table), `api demo-reset` (TRUNCATE, keeps deployment history),
  `warm.ps1`, `demo-ship-bug.ps1`, `failover-setup.ps1` + `vars.RUNNER_LABEL`, fixture mode. Docs: docs/runbook.md.
- **PL-02 (EXT):** `/health/live` and `/health/ready` on the API and on the worker (:8081, new web host), compose
  healthchecks on ready; OTel traces and metrics to the Collector; `Sentinel.Platform` meter (7 instruments, bounded
  labels); Grafana dashboards "Sentinel platform" and "PaymentsApi golden signals" (`--profile observability`).
  Docs: components/observability.md.
- **PL-02 slices A and C (EXT):** `make <subcommand>` wraps `scripts/dev.sh`. With `Sentinel:Seed:History=true`
  (Development, Demo, Fixture appsettings) the seed adds five past incidents INC-1037..INC-1041: resolved or closed,
  each with evidence, findings, a remediation and a schema-valid timeline, so Dev 3's History screen and the report
  endpoint have data. The demo reset re-seeds them, and the live demo incident then gets the key INC-1042.

## Notes for Dev 2 and Dev 3

1. **Approvals reach the orchestrator through a job.** The API stores the decision and enqueues
   `approval.recorded`; the worker calls `IOrchestrator.OnApprovalAsync` (after dispatching an approved rollback).
   Deployment reports reach `OnDeploymentAsync` the same way (`deployment.recorded`).
2. **409 problem type.** Wrong-state writes answer 409 with `type: https://sentinel.dev/problems/invalid-state`
   and `currentState`, so the UI can say why a button did nothing.
3. **Redactor for prompts.** `ISecretRedactor` is registered in the worker. It lives in `Sentinel.Infrastructure`,
   which Agents and Application do not reference. Proposal for the team (shared change): move the interface to
   `Sentinel.Contracts` so Dev 2 can redact prompt inputs (deep-end A4).
4. **Fixture mode** (`DOTNET_ENVIRONMENT=Fixture`) keeps Store and Events real and allows the INC-1042 replay
   endpoint, so Dev 3's UI works with no GitHub, PaymentsApi or LLM.
5. **Demo tools.** The reset and ship-bug scripts expect `demo/tools/bug.patch`, `k6-stop` and `bug-toggle off`
   (manual-steps §12).
6. **CORS.** Only `http://localhost:5173` (plus `SENTINEL_CORS_ORIGINS`). The SignalR client must send credentials
   or use the access-token query string as before.

## Changes to shared folders (need all three to approve)

- `tests/Sentinel.ContractTests/ct14-pending.json` is now empty.
- `tests/Sentinel.ContractTests/Contracts/PipelineGatewayContract.cs`: the CT-07 base request uses a real one-line
  diff.
- No changes to `src/Sentinel.Domain`, `src/Sentinel.Contracts`, `contracts/`, `fixtures/` or `docs/srs`.
- Contract gap: a repeated `POST /deployments` answers 200 with the stored deployment; the contract only declares 201
  (manual-steps §8).

## Tests

Full run on main at `d456dce` (`dotnet build -warnaserror`: 0 warnings):

| Project | Total | Passed | Skipped | Failed |
|---|---|---|---|---|
| All four projects | 284 | 277 | 7 | 0 |

- **Skipped (7):** CT-11 and CT-12 placeholders (Dev 2); the GitHubLive test (opt-in); four bash cases of the gate
  script test (need Git Bash + jq; they run in `backend-ci` on Ubuntu).
- **New ids green:** PL-T30..PL-T41, PL-T43 (database half), CT-07 on the real gateway, CT-12 at the API, CT-13,
  NFR-S3 canary.
- **Manual, need real GitHub / the runner:** PL-T25..PL-T29, PL-T42 (`tests/pipeline/*.ps1`), PL-T43 full
  (`tests/scripts/reset.bats`), PL-T24 (`tests/scripts/smoke.bats`).
- The test Postgres container now allows 500 connections and prunes idle pools quickly; the full suite had
  outgrown the default 100.

## Known issues

- Docker Desktop had stopped overnight on 5 Dec; I started it again to run the suite.
- PowerShell's execution policy blocks `.ps1` scripts on this laptop (manual-steps §11).
- `WebhookDeliveries.Payload` keeps GitHub's raw signed payload unredacted (docs/security.md).
- Sentinel's own spans are dropped by the Collector (loop guard), so self-traces go nowhere until a tracing backend
  is added; self-metrics do reach Prometheus.

## Next

1. Manual steps §1 (push), §2 (public repo), §4 (environments), §5 (runner), §7 (GitHub App), §11 (execution policy).
2. Then the PL-11 live checks (manual-steps §7 steps 12-13) and checkpoint C3: full loop on real parts,
   `PL-T42.ps1` three times, `reset.bats`.
