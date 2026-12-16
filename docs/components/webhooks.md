# GitHub webhooks and the polling fallback (PL-15)

Sentinel follows its fix PR through CI, staging, the production approval and the deploy. GitHub tells it what
happens through webhooks, and a poller fills the gaps when a webhook is late or lost.

```text
GitHub ──POST /api/v1/webhooks/github──► API
                                           │ 1 read raw bytes (≤ 2 MB)
                                           │ 2 HMAC-SHA256 check of X-Hub-Signature-256 ── fail → 401, nothing stored
                                           │ 3 one transaction: INSERT WebhookDeliveries ON CONFLICT DO NOTHING
                                           │                    + INSERT Jobs (webhook.process)
                                           │ 4 202 {"id": delivery, "status": "queued" | "duplicate"}
                                           ▼
worker: webhook.process ──► PipelineEventProcessor ◄── pipeline.poll every 5 s (only while a run is open)
                                 │ upsert PipelineRuns by (run id, job); statuses only move forward
                                 │ link to the remediation (fix branch, or the fix PR's merge commit)
                                 │ commit, then: PipelineStageChanged (timeline) + IOrchestrator.OnPipelineEventAsync
```

| Piece | Where |
|---|---|
| Endpoint | `src/Sentinel.Api/Webhooks/GitHubWebhookController.cs` |
| Store + enqueue | `src/Sentinel.Infrastructure/Pipeline/WebhookIntake.cs` |
| Parsing, signature | `src/Sentinel.Infrastructure/Pipeline/PipelineObservation.cs` |
| Processor (webhook and poll) | `src/Sentinel.Infrastructure/Pipeline/PipelineEventProcessor.cs` |
| Job handlers | `src/Sentinel.Worker/Jobs/PipelineHandlers.cs` |
| Tunnel URL tool | `scripts/set-webhook-url.ps1` (and `.sh`), backed by `scripts/tools/SetWebhookUrl.cs` |

## Signature check

- The body is read as raw bytes before any JSON parsing, because the HMAC covers exactly what GitHub sent.
- The expected value is `sha256=` plus the lowercase hex of HMAC-SHA256(secret, body). It is compared with
  `CryptographicOperations.FixedTimeEquals`.
- A missing, malformed or wrong signature gets 401 problem+json, and nothing is stored.
- The secret comes from `SENTINEL_GITHUB_WEBHOOK_SECRET` (or `Sentinel:GitHub:WebhookSecret`). Without one, every
  delivery is rejected.
- A unit test checks the implementation against GitHub's documented test vector.

## Duplicates, order and the 10 second rule (deep-end O6)

- **Duplicates.** `X-GitHub-Delivery` is the primary key of `WebhookDeliveries`. A redelivery answers
  `202 {"status":"duplicate"}` and stores and enqueues nothing. The contract (`contracts/openapi.yaml`) documents
  202 for both cases, so the endpoint does not return 200 for a duplicate as the playbook suggested.
- **Respond fast.** The delivery row and its `webhook.process` job are written in one transaction, so a delivery
  is never stored without a job. The request makes no GitHub calls and does no orchestrator work. It answers in
  milliseconds; GitHub gives up after 10 s.
- **Out of order.** GitHub does not guarantee ordering. `PipelineRuns` has one row per (run id, job); the
  workflow-level row has `Job = null`, and the unique index uses `NULLS NOT DISTINCT`. The stored status only moves
  forward: Queued < InProgress < Completed. A late `in_progress` after `completed` is ignored. Within the same
  stage, only a row that is not yet completed may change its conclusion: a job waiting for a reviewer is Queued
  with conclusion `ActionRequired`.
- **Retries.** A processing job that is retried after it succeeded finds the delivery already `Processed` and
  skips it. Deliveries for untracked workflows are marked `Ignored`. Tracked are the CI and deployment workflows named on
  a service, the rollbacks Sentinel started, and `Sentinel:Pipeline:Workflows` (empty by default).
- **Re-runs.** "Re-run jobs" in GitHub keeps the run id and raises `run_attempt`. A higher attempt always moves the row
  on, also from Completed back to InProgress; a lower one is ignored (`PipelineRuns.Attempt`).
- **Repositories.** Branch names, merges and runs only count when they come from the repository of the incident's own
  service.

## Linking runs to the fix

| Run | Link |
|---|---|
| `payments-ci` on the fix PR | `head_branch` = `Remediations.BranchName` (`sentinel/fix-INC-1042`) |
| `payments-cd` on `main` after the merge | `pull_request` closed + merged on a `sentinel/fix-*` branch stores `merge_commit_sha` in `Remediations.MergeCommitSha`; the cd run's `head_sha` matches it |
| A rollback | The key `rollback:{id}` in the run name (`display_title`) names the rollback |
| Jobs found by polling | They carry no branch or sha, so they inherit the remediation of another row of the same run |

`MergeCommitSha` is an EF shadow property mapped in Infrastructure (migration `PipelineRunUpsert`), so the shared
`Remediation` entity is unchanged.

## What the orchestrator and the UI see

After the state is committed, every real change:
- publishes **PipelineStageChanged** `{pipelineRunId, workflow, job, status, conclusion, url}` on the incident's
  timeline. This happens only when the run is linked to an incident. The payload is checked against
  `contracts/events.schema.json` in the tests.
- calls `IOrchestrator.OnPipelineEventAsync(PipelineEvent)`. Dev 2's orchestrator decides what each event means:
  CI completed success or failure, production waiting for approval (`Job = production`, `ActionRequired`), deploy
  completed, and so on.

A merged fix PR is passed as a `PipelineEvent` with `Workflow = "pull_request"`, `RunId = 0`,
`Status = Completed` and `Conclusion = Success`; one closed without merging has `Conclusion = Cancelled`. The worker sends
`Conclusion = Failure` itself when GitHub refused to open the pull request on every try.

A failed, cancelled or timed-out deployment or rollback run moves the incident to Escalated, and a re-run moves it back
([add-a-service.md](add-a-service.md#when-a-deployment-fails)).

## Polling, the safety net (deep-end O7)

- `pipeline.poll` runs every `Sentinel:Pipeline:PollInterval` (5 s) while any tracked run is not completed. It
  stops scheduling itself when everything is completed.
- The chain starts when an open run is first recorded, and again at worker start.
- For each open run (the newest `Sentinel:Pipeline:PollBatchSize` per tick, 20 by default) it calls `IPipelineGateway.GetRunAsync`. It feeds the run and its jobs
  through the same processor with synthetic delivery ids `poll:{runId}:{attempt}:{job|-}:{status}:{conclusion}`. Webhooks
  and polling therefore converge: whichever arrives first moves the row, and the other is a no-op.
- A run that started longer ago than `Sentinel:Pipeline:PollGiveUpAfter` is no longer asked about. The default is 35
  days, GitHub's own limit for a run, so a slow production approval is never cut off.
- It is active only when `Sentinel:Pipeline:PollingEnabled = true` (the default) and
  `Sentinel:Adapters:Pipeline = Real`. The simulated gateway knows nothing about real run ids.

## Dev and demo wiring

- **Development:** smee.io relays GitHub to your laptop.
  ```powershell
  npx smee-client --url https://smee.io/<channel> --target http://localhost:8080/api/v1/webhooks/github
  ```
- **Demo:** a cloudflared quick tunnel, then repoint the App without opening GitHub settings:
  ```powershell
  cloudflared tunnel --url http://localhost:8080
  .\scripts\set-webhook-url.ps1 https://<random>.trycloudflare.com
  ```
  This needs `SENTINEL_GITHUB_APP_ID` and `SENTINEL_GITHUB_PRIVATE_KEY_PATH`. It signs an app JWT (RS256) and sends
  `PATCH /app/hook/config`. Use `-DryRun` to see the request without sending it.
- If neither tunnel works on stage, polling still moves the pipeline view within about 5 s.

**Quick checks:**
```powershell
curl.exe -s -o NUL -w "%{http_code}" -X POST http://localhost:8080/api/v1/webhooks/github -H "X-Hub-Signature-256: sha256=bad" -H "X-GitHub-Event: ping" -H "X-GitHub-Delivery: x" -d "{}"   # 401
docker compose -f docker-compose.dev.yml exec postgres psql -U sentinel -d sentinel -c 'select "Workflow","Job","Status","Conclusion" from "PipelineRuns" order by "StartedAt" desc nulls first limit 10'
```

## Tests

| Id | Test |
|---|---|
| PL-T35 | `GitHubWebhookTests.Post_BadOrMissingSignature_401AndNothingStored` (missing, wrong secret, tampered body), `Post_NoSecretConfigured_401`, plus signature unit tests (GitHub's test vector) |
| PL-T36 | `Post_SameDeliveryTwice_StoredOnceProcessedOnce`: one delivery row, one job, one PipelineRuns row, one event, even when the job runs twice |
| PL-T37 | `Process_RequestedInProgressCompleted_…` (row, timestamps, remediation link, three schema-valid PipelineStageChanged events, three orchestrator calls), `Process_CompletedThenInProgress_StaysCompleted`, `Process_MergedPrThenCdJobWaiting_…`, `Process_UntrackedWorkflow_IgnoredNoRow`, `Poll_OpenRunWithoutWebhooks_GatewayStateApplied`, `Poll_FakePipelineAdapter_DoesNothing`, `MovesForward` and parser unit tests |

The payloads in `tests/Sentinel.IntegrationTests/Webhooks/Payloads/` are hand-built in GitHub's shapes. Replace them
with captured deliveries once the App exists.
