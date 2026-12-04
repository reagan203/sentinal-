# Webhook payloads (PL-15)

Hand-built in GitHub's documented shapes (only the fields Sentinel reads, plus a few for realism), because the
GitHub App does not exist yet. Once it does, replace them with deliveries captured through the smee.io relay
(Settings → Developer settings → the App → Advanced → Recent deliveries also shows them), keeping the file names.

| File | Event | Use |
|---|---|---|
| `workflow_run.requested.json` | `workflow_run` requested (status queued) | payments-ci for `sentinel/fix-INC-1042` |
| `workflow_run.in_progress.json` | `workflow_run` in_progress | |
| `workflow_run.completed.json` | `workflow_run` completed, success | |
| `workflow_job.waiting.json` | `workflow_job` waiting | payments-cd `production` waiting for the reviewer |
| `pull_request.closed_merged.json` | `pull_request` closed + merged | merge commit links the cd run to the remediation |
