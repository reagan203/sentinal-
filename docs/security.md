# Security controls (PL-19)

Owner: Dev 1 for the platform rows, Dev 2 for the agent rows. Source: SRS 12 (security controls), NFR-S1..S4,
deep-end S1..S8 and A4. Each row says how the control works today and which test proves it.

## SRS 12 controls

| Risk | Control | How it is implemented | Proved by |
| --- | --- | --- | --- |
| Malicious content in logs or code | Quoted as data in prompts; tool calls checked against an allowlist | Dev 2 (`Sentinel.Agents`). The platform gives them redacted inputs: `ISecretRedactor` is registered in the API and the worker | AI-T18, AI-T20 (Dev 2) |
| Arbitrary command execution | No shell tool; the sandbox runs one fixed script | `DockerSandboxRunner` runs `run-tests.sh` from the image with fixed flags; image and flags are in code, not config (deep-end S4) | PL-T32 |
| Dangerous patches | Path allowlist (`src/`, `tests/`), 200-line cap, sandbox first | `DiffPolicy` in the workspace (platform half); the agent half is Dev 2's | PL-T31, AI-T32, AI-T33 |
| Secret leakage | Redaction before storage and before prompts; secret scanning | `SecretRedactor` (GitHub tokens, JWTs, Bearer and Authorization values, private keys, password pairs, Luhn-checked card numbers) runs on OTLP ingest and sandbox output. The canary test plants a `ghp_` token and scans every text and JSON column plus the API log. gitleaks runs in `backend-ci` (`secrets-scan`); push protection is a repo setting (manual-steps §2) | PL-T08, `HardeningTests.Canary_…` (NFR-S3), `HardeningUnitTests.Redact_CanaryInEachSource_…` |
| Unauthorised approval | Role and state checks on the server; the UI only hides controls | Approver role on every POST (`ApproverWritesConvention`); every approve/reject re-checks the state under `SELECT … FOR UPDATE`; one Approvals row per remediation (unique index) | PL-T17, PL-T39, PL-T40 |
| Forged webhooks | HMAC SHA-256 check, delivery-id idempotency | `GitHubWebhookSignature` on the raw bytes with a fixed-time compare; `WebhookDeliveries` unique on the delivery id | PL-T35, PL-T36 |
| Runaway agents or cost | 40-step guard, 150k tokens, 25 tool calls, 60 s timeouts | Dev 2. Platform side: jobs stop after 3 attempts (then Dead), leases expire | AI-T04, AI-T11, AI-T54; PL-T19 |
| Unsafe production change | GitHub Environment reviewer; no production credentials in Sentinel | The production job waits for a required reviewer (public repo, deep-end S5). Sentinel only reports deployments and answers the gate; it holds no deploy credentials. Rollbacks are approved in Sentinel and dispatched to `production-rollback` | PL-T28 |
| Sandbox escape | `--network none` (internal network), non-root, read-only root fs, no Docker socket, limits | `DockerSandboxRunner`: internal per-run network, user 10001, read-only rootfs, 1 GB, 2 CPUs, 180 s, no socket mount | PL-T32 |
| Settings changed from a browser | Allow-list, Approver only, secrets never returned | `SettingsCatalog` leaves out secrets, the endpoints they are sent to and the Docker endpoint. The API says only whether a secret is set. Each change is stored with the user and logged by name, without the value | PL-T44, PL-T45 |
| Duplicate incidents | Fingerprint of service + rule, 15 min | Dev 2 (detection) | AI-T14 |

## Platform limits and budgets

| Limit | Value | Where |
| --- | --- | --- |
| Login | 30 per client IP per minute, then 429 problem+json with `Retry-After` | `Hardening.LoginPerMinute` |
| Webhooks, bad signature | 30 per client IP per minute, counted only after the HMAC check fails | `WebhookFailureLimiter` |
| Webhooks, signed | 600 per client IP per minute | `Hardening.WebhookPerMinute` |
| Request body | 1 MB by default; OTLP ingest 8 MB; webhooks 2 MB. Over the limit: 413 problem+json | Kestrel limit plus `[RequestSizeLimit]` |
| SignalR client message | 32 KB | `Hardening.MaxHubMessageBytes` |
| HTTP timeouts | GitHub 30 s; Prometheus 5 s per attempt, 10 s total | `GitHubRegistration`, `TelemetryQueryRegistration` |
| Database command | 30 s (advisory-lock waits set their own) | `PersistenceRegistration` |
| Jobs | 3 attempts, then Dead | `JobOptions.MaxAttempts` |
| Sandbox | 180 s, 1 GB, 2 CPUs | `SandboxOptions` |
| Deployment gate | 300 s | `GATE_TIMEOUT_SECONDS` in `sentinel-gate.sh/.ps1` |
| CORS | `http://localhost:5173`, plus `Sentinel:Security:CorsOrigins` or `SENTINEL_CORS_ORIGINS` (comma-separated, e.g. a tunnel) | `Hardening.AddSentinelHardening` |
| Response headers | `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Content-Security-Policy: frame-ancestors 'none'`, `Referrer-Policy: no-referrer` | `UseSentinelSecurityHeaders` |

### Why the webhook limit differs from PL-T41's wording

PL-T41 says "30 requests per minute on /webhooks/github". Real GitHub sends bursts: one `payments-cd` run sends 20+
`workflow_job` events, and through a smee or cloudflared tunnel they all come from one client IP. A plain 30/min limit
would drop real deliveries in the middle of the demo. So the 30/min limit applies only to requests that **fail** the
signature check (checked inside the controller after the HMAC), and signed deliveries get 600/min. PL-T41 still sends
31 bad-signature requests and expects 429 on the 31st; the same test then sends 40 signed deliveries from the same
IP and expects all of them to be accepted.

## Secrets

- Secrets come only from environment variables (`.env`, never committed) or user-secrets. `appsettings*.json` holds
  none.
- **Startup check.** In the `Demo` and `Production` environments the API refuses to start while any of
  `SENTINEL_JWT_KEY`, `SENTINEL_PIPELINE_TOKEN`, `COLLECTOR_TOKEN`, `SENTINEL_SEED_PASSWORD` or the Postgres password
  still has its `.env.example` value. The error names the variables, never the values. `Development` and test
  environments are exempt. `scripts/new-secrets.ps1` prints fresh values; `scripts/up-all.ps1` fills them in when
  it creates a new `.env`.
- `WebhookDeliveries.Payload` keeps GitHub's raw, signed payload for processing and audit. It is the one column the
  canary scan skips: a token a developer commits ends up there exactly as GitHub sent it. Rows are processed and can
  be truncated by the demo reset.
- Structured logs never contain request bodies, tokens or connection strings.

## Token rotation after the event

Rotate all of these, in this order, once the demo is over (or at once if any was exposed):

1. GitHub App private key: App settings → Private keys → Generate a new key, delete the old one, update
   `GITHUB_APP_KEY_FILE` / `SENTINEL_GITHUB_PRIVATE_KEY_PATH`.
2. GitHub App webhook secret: App settings → Webhook secret, then `SENTINEL_GITHUB_WEBHOOK_SECRET`.
3. `SENTINEL_JWT_KEY` (signs out every user).
4. `SENTINEL_PIPELINE_TOKEN`, and the `SENTINEL_TOKEN` secret in the `staging`, `production` and
   `production-rollback` environments.
5. `COLLECTOR_TOKEN` (API and Collector together).
6. `SENTINEL_SEED_PASSWORD` and the seeded users' passwords.
7. LLM provider keys (Dev 2).
8. GHCR packages: check their visibility, and delete demo images you do not want public.
9. If the repo stays public: remove the self-hosted runner, or keep it limited to `main` as set up in PL-13.

`.\scripts\new-secrets.ps1` prints new values for 3 to 6.

## Tests

```powershell
dotnet test --project tests/Sentinel.IntegrationTests --filter-class "Sentinel.IntegrationTests.Api.HardeningTests"
dotnet test --project tests/Sentinel.UnitTests --filter-class "Sentinel.UnitTests.Security.HardeningUnitTests"
.\tests\pipeline\PL-T42.ps1          # manual: 3 cd runs on real GitHub, each <= 4 min (merges 3 PRs)
.\scripts\measure-pipeline.ps1 -Last 3
```

| Id | Test |
| --- | --- |
| PL-T41 | `Login_31RequestsInAMinute_31stIs429WithRetryAfter`, `Webhook_31BadSignatures_31stIs429_SignedBurstStillAccepted`, `Responses_SecurityHeadersCorsAndBodyLimit`, `Kestrel_BodyOver1MbOnOrdinaryRoute_413_IngestAccepts2Mb` |
| PL-T42 | `tests/pipeline/PL-T42.ps1` (Performance, manual) |
| NFR-S3 | `Canary_IngestedThroughApi_FoundNowhereInDatabaseOrLogs`, `Redact_CanaryInEachSource_NeverSurvives` |
| - | `Startup_DemoWithExampleJwtKey_Refuses_DemoWithRealKeys_Starts`, `EnsureNotInUse_…`, `ExampleSecrets_Values_MatchEnvExample` |

## Pipeline speed (NFR-P5, revised to 4 min by deep-end S8)

`scripts/measure-pipeline.ps1` prints per-job durations of the last N `payments-cd` runs and the net pipeline time
(wall clock minus the reviewer wait). What keeps it under 4 minutes is in `docs/components/pipelines.md`: the
runner keeps its buildx and NuGet caches, `scripts/warm.ps1` pre-pulls base images, compose uses `up --wait` with
2 s healthchecks, and synthetic load starts as soon as staging is healthy.
