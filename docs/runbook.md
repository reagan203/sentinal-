# Demo runbook (PL-20)

Owner: Dev 1. Everything below runs in PowerShell from the repo root unless it says WSL. Runner setup is in
[runbook/runner.md](runbook/runner.md); security controls and token rotation are in [security.md](security.md).

## Key design: main moves forward, the reset restores runtime state

`main` is never rewritten (branch protection forbids force-push). Each rehearsal moves forward:

1. `demo-ship-bug.ps1` ships the bug as a **new** PR on top of current main ("Refactor payment persistence", with a
   version bump).
2. Sentinel detects, diagnoses, and opens its fix PR; the fix ships through the same pipeline.
3. main ends healthy, one version higher.

So the reset never touches git history. It closes Sentinel's open PRs, empties runtime tables, and puts both
environments back on the last production version that passed its gate.

## 1. Start from cold (about 5 min)

```powershell
.\scripts\up-all.ps1            # network, dev infra, staging + production, Sentinel containers, smoke
.\scripts\warm.ps1              # pre-pull images, sandbox image + dry run, JIT the API routes
.\scripts\demo-reset.ps1        # clean state + readiness table; must end with READY
```

`up-all.ps1` creates `.env` from `.env.example` with fresh secrets the first time. The containerised API runs as
`Demo` and refuses the example secrets (PL-19).

Webhooks: start the tunnel and point the App at it (manual-steps §7, step 10). Without it the 5 s polling
fallback still moves the pipeline view, a little later.

## 2. Reset between rehearsals (< 90 s)

```powershell
.\scripts\demo-reset.ps1                    # or: .\scripts\demo-reset.ps1 -SkipGitHub
1..3 | % { Measure-Command { .\scripts\demo-reset.ps1 } | Select-Object TotalSeconds }   # each < 90
```

| Step | What happens |
| --- | --- |
| a | k6 stops; Dev 3's bug toggle goes off (`demo/tools`, when present) |
| b | Open PRs labelled `sentinel` on `sentinel/fix-*` branches are closed and their branches deleted; running `payments-cd` runs are cancelled |
| c | `sentinel-api demo-reset`: TRUNCATE (never DELETE) incidents and everything under them, jobs, webhook deliveries, idempotency keys, pipeline runs and telemetry; keep users, catalog, deployments and verifications; re-seed |
| d | Staging and production redeploy the newest production version with a Passed gate verdict (fallback `PAYMENTS_GOOD_TAG`), then smoke |
| e | Worker restart; wait until the API and the worker answer `/health/ready` (the worker is probed inside its container) |
| f | (EXT) Prometheus deletes the old `payments-api` series (admin API, localhost only), so the chart starts flat |
| g | GREEN / AMBER / RED table: API, worker, web, Prometheus targets, Collector, staging, production, runner, GitHub App, webhook path, LLM (`LLM_HEALTH_URL`), sandbox image |

RED or a step warning makes the script exit 1 with `NOT READY`. AMBER items are optional.

PL-T43 (WSL, full stack up): `bats tests/scripts/reset.bats` runs `demo-reset.sh` three times and checks each run
is under 90 s, both environments report the same version, and there are zero incidents.

## 3. Ship the bug (demo 0:30)

```powershell
.\scripts\demo-ship-bug.ps1             # or -NoMerge, and merge the PR on stage
```

The script turns the leak on by default (`demo/tools/bug.patch`). If an earlier rehearsal's fix is in main, it first
brings the leaking code back (the reverse of `fixtures/inc-1042/repo/expected-fix.diff`). It prints the `payments-cd` run
URL; the Deployments screen shows the new version rolling out.

## 4. Approve production (demo 5:45)

The production job waits for the GitHub Environment reviewer. Approve in the GitHub UI (Actions run → Review
deployments), or from a terminal:

```powershell
. .\scripts\lib\repo.ps1
$repo = Get-SentinelRepo
$run = gh run list --repo $repo --workflow payments-cd --limit 1 --json databaseId --jq '.[0].databaseId'
$envId = gh api "repos/$repo/environments/production" --jq .id
gh api -X POST "repos/$repo/actions/runs/$run/pending_deployments" -F "environment_ids[]=$envId" -f state=approved -f comment="demo"
```

## 5. Roll back

In the UI: Service → Roll back. That calls `POST /api/v1/services/{id}/rollback`, which only ever targets a
version that passed its gate. An Approver approves (`POST /api/v1/rollbacks/{id}/approve`) and the worker dispatches
`rollback.yml` to the reviewer-free `production-rollback` environment. By hand, without Sentinel:

```powershell
gh workflow run rollback.yml --repo reagan203/sentinal- -f image_tag=<good tag> -f environment=production -f incident_key=MANUAL -f idempotency_key=manual-$(Get-Date -Format HHmmss)
```

## 6. Switch to failover (about 3 min)

Prepare the second laptop once: `.\scripts\failover-setup.ps1` there, then copy `.env` over out of band (USB stick
or password manager; never git or chat). Then, when the primary fails:

1. Primary (WSL): `sudo ./svc.sh stop` in the runner folder, if the machine still responds.
2. Failover (WSL): `sudo ./svc.sh start` in its runner folder (label `sentinel-demo-failover`).
3. Point the workflows at it: `gh variable set RUNNER_LABEL --repo reagan203/sentinal- --body sentinel-demo-failover`
   (cd.yml and rollback.yml use `vars.RUNNER_LABEL`, default `sentinel-demo`).
4. Failover: `.\scripts\up-all.ps1`, then start a tunnel and `.\scripts\set-webhook-url.ps1 https://<new tunnel>`.
5. `.\scripts\demo-reset.ps1` until READY.

Back to the primary: `gh variable delete RUNNER_LABEL --repo reagan203/sentinal-`, stop the failover runner,
start the primary one, `set-webhook-url.ps1` to the primary tunnel.

## 7. Fixture mode (third fallback)

When live fails twice, play the recorded video from the same point (Dev 3). If even that fails:

```powershell
.\scripts\demo-fixture.ps1 -Replay
```

Every external adapter is Fake and the LLM replays recorded responses (`appsettings.Fixture.json`). INC-1042
replays through the real event pipeline, and the UI must show "simulated" (SRS 19).

## 8. Who says what (SRS 19)

| Time | On screen | Dev 1's part |
| --- | --- | --- |
| 0:30 | A harmless-looking commit is merged; Deployments shows v1.4.2 rolling out | The commit passed review and goes through our normal pipeline (run `demo-ship-bug.ps1` beforehand or live) |
| 5:00 | Approve; the fix PR opens; CI goes green | A human approves, and the fix goes through the same CI as any developer's change. Sentinel acts as a quality gate inside the pipeline |
| 5:45 | Staging verified by the Sentinel gate; production approval in GitHub | It does not stop at a PR: it checks the system recovered. Approve production (§4) |

## 9. After the event

Rotate the tokens listed in [security.md](security.md#token-rotation-after-the-event): GitHub App private key,
webhook secret, JWT key, pipeline token, collector token, LLM keys, and check GHCR package visibility.
