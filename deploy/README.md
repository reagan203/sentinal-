Compose stacks, Collector and Prometheus config, deploy and gate scripts. Owner: Dev 1.

| File | Purpose |
|---|---|
| `otel-collector.yaml`, `prometheus.yml` | Telemetry pipeline (J-06, PL-07) |
| `compose.staging.yml` / `compose.prod.yml` | PaymentsApi stacks: `payments-staging` on :5101, `payments-prod` on :5201, each with its own unpublished Postgres (PL-13) |
| `compose.sentinel.yml` | Containerised Sentinel: one-shot `migrate` and `seed`, then API (:8080) and worker (the only service with the Docker socket); `web` behind the `web` profile |
| `deploy.sh` / `deploy.ps1` | `deploy.sh <staging\|production> <tag> <version>`: `compose up --wait`, then waits until `/version` reports `<version>` (deep-end S7) |
| `smoke.sh` / `smoke.ps1` | Health 200, version matches the container, own database (PL-T24) |
| `version.sh` | Reads `/version` (JSON `version` field or plain text) |
| `report-deployment.sh` | `POST /api/v1/deployments` with the pipeline token (cd.yml, rollback.yml) |
| `sentinel-gate.sh` / `sentinel-gate.ps1` | Polls the verification verdict: Passed → 0, Failed/Inconclusive/timeout → 1 (PL-12, real endpoint PL-16) |
| `synthetic-load.sh` | Staging load during verification (deep-end T8): k6 if present, else curl |
| `dev/fake-gate/` | WireMock mappings for `scripts/fake-gate.ps1 pass\|fail`, the offline fallback since PL-16 made the gate real |

All stacks share the external Docker network `sentinel-net` (created by `scripts/dev.* up`, `deploy.sh` and
`scripts/up-all.ps1`), so PaymentsApi reaches `otel-collector:4318` and Sentinel reaches `postgres` and `prometheus`.
