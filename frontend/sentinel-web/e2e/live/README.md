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
   docker compose -f deploy/compose.sentinel.yml -f deploy/compose.ai.yml --env-file .env up -d --build sentinel-api sentinel-worker sentinel-seed
   .\scripts\demo-reset.ps1 -SkipGitHub -SkipDeploy     # clean slate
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
npm run test:e2e:live                                  # flows 1-3 and 5-7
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
docker compose -f deploy/compose.sentinel.yml -f deploy/compose.ai.yml -f frontend/sentinel-web/e2e/live/compose.regression.yml --env-file .env up -d --force-recreate --no-deps sentinel-api sentinel-worker
```

Run the happy path to the approval. On Deployments, staging fails its recovery check and production is
never reached. If Sentinel proposes a rollback, the Rollback panel appears: **Approve rollback**. Point
to say: a bad fix never reaches production.

Playwright: `$env:LIVE_VARIANT = 'regression'; npm run test:e2e:live -- -g "Staging regression"`, then
`Remove-Item Env:LIVE_VARIANT`.

Back to normal: run the same compose command without `-f frontend/sentinel-web/e2e/live/compose.regression.yml`.

After the failed check the incident goes straight to *Escalated*: production was never touched, so there is
nothing to roll back. On Investigation the approver can then **Close incident**.

### 5. Recorded AI instead of the live model (no API key, no cost, no internet)

Set `SENTINEL_LLM_ADAPTER=Fake` in `.env` and recreate the worker:

```powershell
docker compose -f deploy/compose.sentinel.yml -f deploy/compose.ai.yml --env-file .env up -d --force-recreate --no-deps sentinel-worker
```

Every flow above works the same, with recorded agent answers. Use it for rehearsals, or when the
Gemini quota or the venue network is a risk. `Real` again for the live model.

### 6. Accounts: sign up, change password, become an Approver

Open `/signup` and create an account: it is signed in as a Viewer. The account menu (bottom left) has
**Change password**. As `approver@acme.test`, the same menu has **Users**, where **Make Approver** raises the
role. It ends their sessions, so they sign in again with the new role. Sign-up needs `SENTINEL_REGISTRATION_ENABLED=true`.

Playwright: flow 5.

### 7. By hand

The approver changes an alert rule (**Alert rules** on Overview) and changes it back, reports an incident
(**Report an incident** on Overview), ships its fix, then proposes a rollback on Deployments and approves it. A rollback
needs an earlier version that passed its recovery check, so on an empty database run flow 1 first.

Playwright: flow 6.

### 8. Set up people and services

As the approver, **Users** → **Add a user** creates an account and shows a temporary password once. Its owner signs in,
must choose a new password, and then reaches Overview. **Turn off** ends their session at once. **Services** in the account
menu edits a service and connects a repository. Close a reported incident from *Detected* to dismiss a false alarm.

On **Services** → **Fix settings**, clear the sandbox image: the card reads *Diagnosis only*. Put it back afterwards.

Playwright: flow 7 (without the fix settings).

### 9. Failed deployment: GitHub fails, a person decides

```powershell
docker compose -f deploy/compose.sentinel.yml -f deploy/compose.ai.yml -f frontend/sentinel-web/e2e/live/compose.failed-deployment.yml --env-file .env up -d --force-recreate --no-deps sentinel-worker
```

Run the happy path to the approval. The first staging deployment fails and the incident goes to *Escalated*, with the
reason and a link to the run on Investigation. The approver can **Close incident**. Leave it alone and the simulated
GitHub re-runs the deployment 40 seconds later: the incident picks up where it was and ends *Resolved*.

Playwright: `$env:LIVE_VARIANT = 'failed-deployment'; npm run test:e2e:live -- -g "Failed deployment"`, then
`Remove-Item Env:LIVE_VARIANT`. Back to normal: the same compose command without that file.

### 10. Offline fallback: the dashboard on mock data

When the backend is unavailable, set `VITE_ENABLE_MSW=true` in `frontend/sentinel-web/.env.local` and
restart `npm run dev`. The dashboard replays the recorded INC-1042 incident from start to resolution;
every screen shows the *simulated* tag. No Docker needed.

## Local overrides in this folder

These layer on `deploy/compose.sentinel.yml` + `deploy/compose.ai.yml` without changing Dev 1's files.

| File | What it changes |
| --- | --- |
| `compose.real-telemetry.yml` | `Telemetry: Real`: reads PaymentsApi metrics from Prometheus instead of sample data |
| `compose.regression.yml` | The simulated recovery check fails (variation 4) |
| `compose.failed-deployment.yml` | The first staging deployment of each fix fails, then is re-run (variation 9) |

## Between runs

```powershell
.\scripts\demo-reset.ps1 -SkipGitHub -SkipDeploy
```

Empties incidents and pipeline state and re-seeds the history, so the next run starts clean.

## When a flow fails

- **Times out waiting for "View proposed fix"**: the agents stalled. `docker logs sentinel-sentinel-worker-1 --tail 40`.
  A `429` is the Gemini rate limit (wait a minute); a `404` is a wrong `GEMINI_MODEL`.
- **"ended in Escalated" or "NeedsHumanInvestigation"**: the AI could not produce a usable fix. Retry, or use a
  stronger model, or variation 5.
- **Login fails**: `SENTINEL_SEED_PASSWORD` is not set in this terminal (setup step 3).
- The report under `playwright-report/live` has the video and trace of every failed step.
