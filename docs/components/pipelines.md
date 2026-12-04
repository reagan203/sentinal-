# PaymentsApi pipelines (PL-12)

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

**Fake gate while PL-16 is not built.**
- `.\scripts\fake-gate.ps1 pass` (or `fail`) runs WireMock on :8080 with the mappings in `deploy/dev/fake-gate/`.
- `POST /deployments` returns `dep-test`.
- The verification endpoint answers Pending, Pending, then Passed (or Failed).
- I checked both modes end to end with the real scripts in a Linux container. Pass mode exits 0. Fail mode exits 1
  and prints the signals.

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

## Environments, secrets, variables

| Name | Kind | Where | Value |
|---|---|---|---|
| `staging` | environment | | no reviewers; branches: `main` |
| `production` | environment | | required reviewer = Approver; branches: `main` |
| `production-rollback` | environment | | no reviewers; branches: `main` |
| `SENTINEL_TOKEN` | secret | all three environments | `SENTINEL_PIPELINE_TOKEN` |
| `SENTINEL_URL` | repo variable | | `http://localhost:8080` |
| `PAYMENTS_SERVICE_ID` | repo variable | | `5e6d0a2b-0000-4000-8000-000000000101` |
| `GITHUB_TOKEN` | built in | | GHCR push (`packages: write`) |

## Assumptions to confirm with Dev 3

- Layout: `demo/PaymentsApi/PaymentsApi.sln`, `demo/PaymentsApi/Dockerfile` and `demo/PaymentsApi/version.txt`.
- `/version` returns `{"version":"x.y.z"}` or plain text.
- `/health` exists, and the image has `curl` for the compose healthcheck.
- The bug toggle environment variable is `PAYMENTS_LEAK_CONNECTIONS`.
- `demo/tools/load.js` reads `BASE_URL`, `RPS`, `DURATION` and `SYNTHETIC`.

## Tests (manual, with `gh`)

Each script in `tests/pipeline/` prints PASS or FAIL and the run URL. They drive real GitHub, so they need the
manual steps done first: push access, environments and the runner.

| Id | Script | Checks |
|---|---|---|
| PL-T25 | `PL-T25.ps1 -TestFile <regression test file>` | A broken regression test makes `payments-ci` fail, and the PR is BLOCKED |
| PL-T26 | `PL-T26.ps1` | After a version bump: image in GHCR, staging deployed and reported |
| PL-T27 | `PL-T27.ps1` | Fake gate in fail mode: `verify-staging` fails and `production` never runs |
| PL-T28 | `PL-T28.ps1 [-Approve]` | The run sits in `waiting` with a production `pending_deployments` entry |
| PL-T29 | `PL-T29.ps1 -ImageTag 1.4.1-<sha>` | After a rollback dispatch, `/version` reports 1.4.1 and the deploy step takes ≤ 60 s |

`backend-ci` lints every workflow with actionlint (`.github/actionlint.yaml` declares the `sentinel-demo` label)
and runs `scripts/check-workflows.sh` (S6).

Once `payments-ci` has run once, make it a required check:

```powershell
gh api -X POST "repos/reagan203/sentinal-/branches/main/protection/required_status_checks/contexts" -f "contexts[]=payments-ci / build-test"
```
