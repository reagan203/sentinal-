# Live demo flows

Step-by-step scripts for running Sentinel end to end against the real stack (dashboard, API, worker,
Postgres, LLM), by hand or with Playwright. Every Playwright run records a video and a trace of each
flow, so a passing run is also a backup recording of the demo.

What is real and what is simulated in this setup:

| Real | Simulated |
| --- | --- |
| Dashboard, API, Postgres, live updates (SignalR) | Detection: the incident is raised by hand (no live PaymentsApi yet) |
| Orchestrator and the five agents | Sandbox run |
| LLM (Gemini, or recorded answers with `SENTINEL_LLM_ADAPTER=Fake`) | GitHub CI, merge, staging and production deploys, recovery check |

## Setup (once per session)

All commands are PowerShell from the repo root.

1. Start Docker Desktop and wait for **Engine running**.
2. Start the backend (database, metrics, collector, then the API and worker with the real orchestrator):
   ```powershell
   docker compose -f docker-compose.dev.yml --env-file .env up -d --wait postgres prometheus otel-collector
   $env:SENTINEL_GIT_SHA = git rev-parse --short HEAD
   docker compose -f deploy/compose.sentinel.yml -f deploy/compose.ai.yml -f frontend/sentinel-web/e2e/live/compose.gemini-model.yml --env-file .env up -d --build sentinel-api sentinel-worker sentinel-seed
   .\scripts\demo-reset.ps1 -SkipGitHub -SkipDeploy     # clean slate; ignore the final sandbox-image error
   ```
3. Make the seeded password available to Playwright in this terminal only:
   ```powershell
   $env:SENTINEL_SEED_PASSWORD = (Select-String -Path .env -Pattern '^SENTINEL_SEED_PASSWORD=(.+)$').Matches[0].Groups[1].Value
   ```
4. Start the dashboard on the real API (`VITE_ENABLE_MSW=false` in `frontend/sentinel-web/.env.local`):
   ```powershell
   cd frontend/sentinel-web
   npm run dev
   ```

Sign-in: `approver@acme.test` or `viewer@acme.test`, password `SENTINEL_SEED_PASSWORD` from `.env`.

## Run the flows with Playwright

In a second terminal, from `frontend/sentinel-web` (with `SENTINEL_SEED_PASSWORD` set as in step 3):

```powershell
npm run test:e2e:live                                  # flows 1-3
npm run test:e2e:live -- -g "Happy path"               # one flow
npm run test:e2e:live -- --headed                      # watch the browser while it runs
npx playwright show-report playwright-report/live      # videos, traces and the step list per flow
```

`LIVE_SLOWMO=0` removes the slight slow-down that keeps the recordings watchable. Expect several
minutes per flow: the agents call the LLM a few times and the simulated pipeline takes about 90 s.

## The variations

### 1. Happy path: approve, ship, verify (the main demo)

| Step | Screen | What to show and say |
| --- | --- | --- |
| 1 | Terminal | Raise the incident (`start-incident.ps1`, or Playwright does it). "Error rate spiked after a deploy." |
| 2 | Overview | The new incident appears without a refresh. |
| 3 | Investigation | The case log fills in live; evidence and suspects appear. "Every claim has sealed evidence." |
| 4 | Investigation | **View proposed fix** appears as soon as the AI has a fix. Click it. |
| 5 | Remediation | Explanation, risks, diff, sandbox result. Once the incident is *Awaiting approval*, **Approve**. |
| 6 | Deployments | CI, staging, the recovery check (before/after), production. |
| 7 | History | The incident is resolved. "It ends only when the metrics prove recovery." |

Playwright: flow 1.

### 2. Reject: a human says no

Steps 1-5 as above, then on Remediation: **Reject**, enter a reason (at least 10 characters),
**Reject fix**. The panel shows *Decision recorded: Rejected* and nothing ships. Point to say: the AI
proposes, a person decides.

Playwright: flow 2.

### 3. Viewer: read-only role

Raise an incident and wait until it is *Awaiting approval*. Sign in as `viewer@acme.test` (a second
browser window side by side with the approver works well). Follow Investigation → View proposed fix.
The decision panel reads *Read-only access. Approving and rejecting a fix need the Approver role.* and
there are no buttons.

Playwright: flow 3.

### 4. Staging regression: the fix fails the recovery check

Switch the simulated recovery check to fail, then recreate the API and worker:

```powershell
docker compose -f deploy/compose.sentinel.yml -f deploy/compose.ai.yml -f frontend/sentinel-web/e2e/live/compose.gemini-model.yml -f frontend/sentinel-web/e2e/live/compose.regression.yml --env-file .env up -d --force-recreate --no-deps sentinel-api sentinel-worker
```

Run the happy path to the approval. On Deployments, staging fails its recovery check and production is
never reached. If Sentinel proposes a rollback, the Rollback panel appears: **Approve rollback**. Point
to say: a bad fix never reaches production.

Playwright: `$env:LIVE_VARIANT = 'regression'; npm run test:e2e:live -- -g "Staging regression"`, then
`Remove-Item Env:LIVE_VARIANT`.

Back to normal: run the same compose command without `-f frontend/sentinel-web/e2e/live/compose.regression.yml`.

This is the least rehearsed path: check what the orchestrator does after the failed gate on a first
run (rollback proposal, escalation) before showing it.

### 5. Recorded AI instead of the live model (no API key, no cost, no internet)

Set `SENTINEL_LLM_ADAPTER=Fake` in `.env` and recreate the worker:

```powershell
docker compose -f deploy/compose.sentinel.yml -f deploy/compose.ai.yml -f frontend/sentinel-web/e2e/live/compose.gemini-model.yml --env-file .env up -d --force-recreate --no-deps sentinel-worker
```

Every flow above works the same, with recorded agent answers. Use it for rehearsals, or when the
Gemini quota or the venue network is a risk. `Real` again for the live model.

### 6. Offline fallback: the dashboard on mock data

When the backend is unavailable, set `VITE_ENABLE_MSW=true` in `frontend/sentinel-web/.env.local` and
restart `npm run dev`. The dashboard replays the recorded INC-1042 incident from start to resolution;
every screen shows the *simulated* tag. No Docker needed.

## Local overrides in this folder

These layer on `deploy/compose.sentinel.yml` + `deploy/compose.ai.yml` without changing Dev 1's files.

| File | What it changes |
| --- | --- |
| `compose.gemini-model.yml` | Passes `GEMINI_MODEL` from `.env` to the worker (otherwise the code default, `gemini-2.0-flash`) |
| `compose.real-telemetry.yml` | `Telemetry: Real`: reads PaymentsApi metrics from Prometheus instead of sample data |
| `compose.regression.yml` | The simulated recovery check fails (variation 4) |

### Note for Dev 1

`deploy/compose.ai.yml` passes `GEMINI_API_KEY` but not the model, so the worker can only run `gemini-2.0-flash`.
Proposed one-line addition under `Sentinel__Gemini__cfgApiKey`, plus `GEMINI_MODEL=` in `.env.example`:

```yaml
      Sentinel__Gemini__cfgModel: ${GEMINI_MODEL:-gemini-2.0-flash}
```

Once that is in `deploy/compose.ai.yml`, `compose.gemini-model.yml` can be deleted.

## Between runs

```powershell
.\scripts\demo-reset.ps1 -SkipGitHub -SkipDeploy
```

Empties incidents and pipeline state and re-seeds the history, so the next run starts clean. The
script ends with an error about `sentinel-sandbox-payments` on Windows PowerShell 5.1; the reset itself
has finished by then.

## When a flow fails

- **Times out waiting for "View proposed fix"**: the agents stalled. `docker logs sentinel-sentinel-worker-1 --tail 40`.
  A `429` is the Gemini rate limit (wait a minute); a `404` is a wrong `GEMINI_MODEL`.
- **"ended in Escalated" or "NeedsHumanInvestigation"**: the AI could not produce a usable fix. Retry, or use a
  stronger model, or variation 5.
- **Login fails**: `SENTINEL_SEED_PASSWORD` is not set in this terminal (setup step 3).
- The report under `playwright-report/live` has the video and trace of every failed step.
