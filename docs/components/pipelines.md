# PaymentsApi pipelines (PL-12, gate PL-16)

The pipeline is part of the product (SRS 11). The bug reaches production through it, and Sentinel's fix leaves
through it.

| Workflow | File | Trigger | Runner |
|---|---|---|---|
| `payments-ci` | `.github/workflows/ci.yml` | PR touching `demo/PaymentsApi/**` | `ubuntu-latest` (never self-hosted for PRs, S6) |
| `payments-cd` | `.github/workflows/cd.yml` | push to `main` touching `demo/PaymentsApi/**`, manual | `[self-hosted, sentinel-demo]` |
| `payments-rollback` | `.github/workflows/rollback.yml` | `workflow_dispatch` (Sentinel, PL-14) | `[self-hosted, sentinel-demo]` |

## payments-cd

```text
build ──► deploy-staging ──► verify-staging ──────────────► production
 │         │ deploy.sh        │ synthetic load (T8, 70 s)    │ ⏸ required reviewer (environment: production, S5)
 │         │ POST /deployments│ sentinel-gate.sh             │ deploy.sh production
 │         ▼ deployment_id    │  Passed → continue           │ POST /deployments
 │                            │  Failed/Inconclusive → stop  │ smoke.sh production
 ▼                            ▼  no verdict in 300 s → stop  ▼ job summary
 image ghcr.io/<owner>/payments-api:<version>-<sha7> (immutable, SRS A.4)
```

**build**
- Reads `demo/PaymentsApi/version.txt` and tags the image `<version>-<sha7>`.
- Pushes to GHCR, using a local buildx cache on the runner.
- Decides the deployment type. It is **Fix** when the merged PR's head branch starts with `sentinel/fix-`. In that
  case `remediationId` is read from the PR body marker `<!-- sentinel:remediation=<id> -->`, which PL-14 writes.
  Otherwise the type is **Normal**.

**deploy-staging**
- Runs `deploy/deploy.sh staging <tag> <version>`, which waits until `/version` reports the new version (S7).
- Then runs `deploy/report-deployment.sh`, which posts `POST /api/v1/deployments` (SRS 10.4) with the pipeline
  token.

**verify-staging**
- Starts `deploy/synthetic-load.sh` at 20 rps for 70 s with `X-Synthetic: true`. Without that load, staging sees
  fewer than 50 requests and the verifier answers Inconclusive (T8).
- Then runs `deploy/sentinel-gate.sh <deploymentId>`.

**production**
- Pauses for the required reviewer, then deploys, reports and runs the smoke test.

Concurrency groups `deploy-staging` and `deploy-production` use `cancel-in-progress: false`, so two merges never
deploy out of order (S7).

### Timing budget

| Job | Budget | Notes |
|---|---|---|
| build | ≤ 3 min | buildx local cache on the runner |
| deploy-staging | ≤ 1 min | `--wait` + version poll (60 s cap) |
| verify-staging | ≤ 6 min (timeout) | about 70 s of load; the gate gives up at 300 s |
| production | about 1 min after approval | |

## Gate script

`deploy/sentinel-gate.sh <deploymentId>` polls `GET /api/v1/deployments/{id}/verification` every 5 s.

| Verdict | Exit code |
|---|---|
| `Passed` | 0 |
| `Failed` or `Inconclusive` | 1, after printing the reason plus the baseline and post-deploy signals |
| `Pending` | keeps polling |
| no verdict within 300 s | 1 |

The token is passed to curl on stdin (`--config -`), so it never appears on a command line or in the logs.
`deploy/sentinel-gate.ps1` is the local equivalent.

### The gate endpoint (PL-16)

The gate is real since PL-16. `src/Sentinel.Api/Controllers/DeploymentsController.cs` serves the routes and
`src/Sentinel.Infrastructure/Deployments/DeploymentService.cs` does the work.

| Route | Who | What |
|---|---|---|
| `POST /api/v1/deployments` | pipeline token or Approver | Records a deployment, see below. 201 `{id, verificationUrl}` |
| `GET /api/v1/deployments/{id}/verification` | pipeline token or any user | `{deploymentId, result, baseline, post, reason, checkedAt}` (SRS 10.4) |
| `GET /api/v1/deployments/{id}` | any user | The deployment |
| `GET /api/v1/services/{id}/deployments?environment=` | any user | Newest first, at most 100 |

**Recording a deployment**
- The body is exactly SRS 10.4. The checks:
  - `serviceId` is the service name (`payments-api`) or its uuid.
  - `environment` is `staging` or `production`.
  - `commitSha` is 7 to 40 hex characters.
  - `type` is `Normal`, `Fix` or `Rollback`.
  - `imageTag` contains the version.
- An unknown service, environment or remediation gets 404.
- **Idempotent on (pipelineRunId, environment).** A re-run job that reports again gets 200 with the same body, and
  nothing new is stored or published. The unique index `IX_Deployments_ExternalRunId_EnvironmentId` backs this up.
  The shared contract lists only 201 for this route, so the 200 is not declared in the live OpenAPI document
  (CT-14 compares the two); `report-deployment.sh` accepts any 2xx. Proposal for the next contract PR: add 200.
- The row is stored with `Status = Succeeded`, `TriggeredBy = github-actions#<run id>`, and the run id and
  remediation id as shadow columns (`ExternalRunId`, `RemediationId`). The shared Domain entity is unchanged.
- The same transaction enqueues a `deployment.recorded` job. The worker calls `IOrchestrator.OnDeploymentAsync`
  (Dev 2's verifier, recovery check and guard start there), so the orchestrator hears about the deployment even if
  the API restarts.
- After the commit:
  - With a `remediationId`, `DeploymentRecorded` goes on that incident's timeline.
  - Always, a lightweight `DeploymentRecorded` goes to the SignalR `overview` group, so the Deployments screen
    refreshes. It is not stored, because IncidentEvents needs an incident.

**Verdicts never flip.**
- A stored verdict is always served from `DeploymentVerifications`.
- Otherwise `IDeploymentVerifier.VerifyAsync` decides.
  - Pending is returned and not stored.
  - Any other verdict is inserted once, guarded by a unique index on `DeploymentId` where `Result <> 'Pending'`. The
    stored row is then returned, so concurrent polls agree.
- The worker stores the Passed or Failed verdict it acts on as well (`RecordingDeploymentVerifier`), so a release is
  verified, and can be rolled back to, without anyone opening the Deployments screen.

**Real and simulated verifier.** With `Sentinel:Adapters:Verifier = Real` both the API and the worker compare the
telemetry before and after the deployment (`DeploymentVerifier`). With `Fake` they use
`SimulatedDeploymentVerifier`. It reads the deployment from the database and answers Pending for
`Sentinel:FakeVerifier:PendingSeconds` (default 20) after the report, then `Sentinel:FakeVerifier:Result`
(`Passed`, `Failed` or `Inconclusive`, default Passed). Reasons start with `[simulated]`.

```powershell
$env:Sentinel__FakeVerifier__Result = "Failed"; dotnet run --project src/Sentinel.Api
$env:SENTINEL_URL = "http://localhost:8080"; $env:SENTINEL_TOKEN = "<pipeline token>"
.\deploy\sentinel-gate.ps1 <deploymentId>; $LASTEXITCODE      # 1
```

### Timing rules agreed with Dev 2 (deep-end S7, S8, T7)

| Rule | Value |
|---|---|
| Post-deploy window | 60 s |
| Window start | when `/version` on the target reports the deployed version (deploy.sh waits for this before reporting), plus a 10 s warm-up |
| Baseline | the 60 s before the deploy |
| Series | split by `service_version`, so old and new pods are never mixed |
| Too little traffic | fewer than 50 requests in the window is Inconclusive; `synthetic-load.sh` provides the traffic on staging |
| NFR-P5 | at most 4 min for staging, the gate and production (production starts when the reviewer approves) |

The fake verifier's default of 20 s keeps rehearsals short. The real verifier uses the 60 s window, so the gate
answers about 70 s after the report.

### Offline fallback

`.\scripts\fake-gate.ps1 pass|fail` still runs WireMock on :8080 with the mappings in `deploy/dev/fake-gate/`. It is
only for working without the API (stop the API first, because both use :8080). `PL-T27.ps1` and `PL-T28.ps1` use the
real API by default and the fallback with `-OfflineFakeGate`.

## Rollback

Sentinel dispatches `payments-rollback` (PL-14) once a human has approved the rollback in Sentinel (FR-19). The
`production-rollback` environment therefore has no reviewers.

**Inputs:** `image_tag`, `environment`, `idempotency_key`, `incident_key`.

**Idempotency (O1).**
- The concurrency group `rollback-<key>` queues a duplicate dispatch.
- The first step skips the deploy when the target already runs `image_tag`. It reads the running container, so it
  needs no API call; `GET /services/{id}/deployments` only accepts user JWTs, not the pipeline token.

**Steps:** check that the tag exists in GHCR (`docker manifest inspect`), run `deploy.sh`, report with
`type: Rollback`, then run `smoke.sh`.

**By hand:**

```powershell
gh workflow run payments-rollback --repo reagan203/sentinal- -f image_tag=1.4.1-ab12cd3 -f environment=production -f idempotency_key=manual-$(Get-Date -Format yyyyMMddHHmm)
```

## Approving production

- **In the UI:** Actions → the payments-cd run → "Review deployments" → tick production → Approve and deploy.
- **From PowerShell (E2E-06):**

```powershell
$repo = "reagan203/sentinal-"
$run = gh run list --repo $repo --workflow payments-cd --limit 1 --json databaseId --jq '.[0].databaseId'
$envId = gh api "repos/$repo/environments/production" --jq .id
gh api -X POST "repos/$repo/actions/runs/$run/pending_deployments" -F "environment_ids[]=$envId" -f state=approved -f comment="Approved for INC-1042"
```

## Simulated delivery (Pipeline = Fake)

With `Sentinel:Adapters:Pipeline = Fake` the worker plays the part of GitHub, so a fake-mode incident runs the whole
loop to Resolved with no repo, runner or token. `SimulatedPipelineGateway` hands each new PR and each new workflow
dispatch to `JobPipelineSimulation`. A retried open or dispatch is idempotent and starts nothing new. The simulation
queues a `pipeline.simulate` job (`SimulatedDeliveryHandler`), and each step is a job with `NotBefore`, never a
`Task.Delay`.

| Step | What is reported, through the same code the real path uses |
|---|---|
| ci-queued, ci-running, ci-completed | the service's CI workflow Queued, InProgress, Completed Success (`PipelineEventProcessor`, linked by fix branch), then the auto-merge with a fake merge SHA |
| cd-staging | the service's deployment workflow InProgress, staging deployment via `DeploymentService` (next patch version, image `ghcr.io/<owner>/<service>:<version>-<sha7>`), staging job Success |
| cd-gate | asks `IDeploymentVerifier` every `GatePollEvery` until it answers or `GateTimeout` passes; Passed opens the production job as ActionRequired, anything else fails the run |
| cd-production | after `ProductionApprovalAfter`: production job InProgress, production deployment, job and run Completed Success |
| rollback | for a rollback dispatch: a Rollback deployment of the requested image, linked to the rollback remediation |

Options live under `Sentinel:Fakes:Pipeline`: `QueuedFor` (5 s), `RunningFor` (20 s), `AutoMerge` (true),
`ProductionApprovalAfter` (15 s), `GatePollEvery` (5 s), `GateTimeout` (5 min), and to try a failed deployment
`FailDeploymentTo` (`staging` or `production`; the first deployment of each fix fails) with `RerunAfter` (zero: nobody re-runs it). With the fake verifier's 20 s
window a demo incident goes from approval to Resolved in about 90 s on a laptop. The production approval is
simulated too; the real path waits for a human reviewer on the Environment.

Tests: `SimulatedDeliveryTests` (integration, Postgres): the chain from PR to production with every run and
deployment linked to the fix, a retried PR open queuing nothing new, the rollback deployment, and the version bump.

## Environments, secrets, variables

| Name | Kind | Where | Value |
|---|---|---|---|
| `staging` | environment | | no reviewers; branches: `main` |
| `production` | environment | | required reviewer = Approver; branches: `main` |
| `production-rollback` | environment | | no reviewers; branches: `main` |
| `SENTINEL_TOKEN` | secret | all three environments | `SENTINEL_PIPELINE_TOKEN` |
| `SENTINEL_URL` | repo variable | | `http://localhost:8080` |
| `PAYMENTS_SERVICE_ID` | repo variable | | `5e6d0a2b-0000-4000-8000-000000000101` |
| `GITHUB_TOKEN` | built in | | GHCR push (`packages: write`), and the pull in each deploy job: the token of one job stops working when that job ends |

## Assumptions to confirm with Dev 3

- Layout: `demo/PaymentsApi/PaymentsApi.sln`, `demo/PaymentsApi/Dockerfile` and `demo/PaymentsApi/version.txt`.
- `/version` returns `{"version":"x.y.z"}` or plain text.
- `/health` exists, and `dotnet PaymentsApi.dll healthcheck` probes it for the compose healthcheck (older images have
  `curl` instead; the stacks accept both, so a rollback to one still starts).
- The bug toggle environment variable is `PAYMENTS_LEAK_CONNECTIONS`.
- `demo/tools/load.js` reads `BASE_URL`, `RPS`, `DURATION` and `SYNTHETIC`.

## Tests (manual, with `gh`)

Each script in `tests/pipeline/` prints PASS or FAIL and the run URL. They drive real GitHub, so they need the
manual steps done first: push access, environments and the runner.

| Id | Script | Checks |
|---|---|---|
| PL-T25 | `PL-T25.ps1 -TestFile <regression test file>` | A broken regression test makes `payments-ci` fail, and the PR is BLOCKED |
| PL-T26 | `PL-T26.ps1` | After a version bump: image in GHCR, staging deployed and reported |
| PL-T27 | `PL-T27.ps1 [-OfflineFakeGate]` | The API runs with `Sentinel__FakeVerifier__Result=Failed`: `verify-staging` fails and `production` never runs |
| PL-T28 | `PL-T28.ps1 [-Approve] [-OfflineFakeGate]` | The run sits in `waiting` with a production `pending_deployments` entry |
| PL-T29 | `PL-T29.ps1 -ImageTag 1.4.1-<sha>` | After a rollback dispatch, `/version` reports 1.4.1 and the deploy step takes ≤ 60 s |
| PL-T42 | `PL-T42.ps1 [-Cycles 3]` | Three cd runs in a row (bump, PR, merge, auto-approve production): each staging + gate + production <= 4 min. Merges 3 PRs on the real repo. Per-job times: `scripts/measure-pipeline.ps1 -Last 3` (docs/security.md) |

`backend-ci` lints every workflow with actionlint (`.github/actionlint.yaml` declares the `sentinel-demo` label)
and runs `scripts/check-workflows.sh` (S6).

Once `payments-ci` has run once, make it a required check:

```powershell
gh api -X POST "repos/reagan203/sentinal-/branches/main/protection/required_status_checks/contexts" -f "contexts[]=payments-ci / build-test"
```

## Automated gate tests (PL-16)

| Id | Test |
|---|---|
| PL-T38 | `DeploymentGateTests`: POST is idempotent per (run, environment) and links version, sha, environment and remediation; validation and auth answers (400, 401, 403, 404); a verdict is stored once and never flips; `sentinel-gate.sh` and `sentinel-gate.ps1` against a Kestrel test server exit 0 for Passed and 1 for Failed, Inconclusive and no verdict (`GATE_TIMEOUT_SECONDS=3`) |
| CT-13 | `SimulatedDeploymentVerifierContractTests`: Pending until the window has elapsed, on a real database |

The bash cases need bash, curl and jq. They are skipped on a machine without them (Windows without jq) and always
run in `backend-ci` on ubuntu-latest.
