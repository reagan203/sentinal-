# Sentinel demo tools

Load, leak toggle and stop tools for the PaymentsApi demo (UI-14). Owner: Dev 3.

| File | What it does |
|---|---|
| `load.js` | k6 script: steady `POST /payments` load at a fixed rate |
| `lib/load-config.js` | Config, request and result rules used by `load.js` (plain JS, unit tested) |
| `k6-start.ps1` / `k6-start.sh` | Starts `load.js` in the background and records its PID |
| `k6-stop.ps1` / `k6-stop.sh` | Stops the demo load, and only the demo load |
| `bug-toggle.ps1` / `bug-toggle.sh` | Turns the planted connection leak on or off |
| `tests/` | Automated tests (`npm test`) |

## Prerequisites

- **k6** for load:
  - Windows: `winget install k6 --source winget`
  - macOS: `brew install k6`
  - Linux: see https://grafana.com/docs/k6/latest/set-up/install-k6/
  - Check it with `k6 version`.
- **A running PaymentsApi.** In the compose stacks, staging is `http://localhost:5101` and production is `http://localhost:5201`. To run it locally, see `demo/PaymentsApi/README.md`.

> **Warning: this load can take down the target.** With the leak on, it exhausts the target's database connection pool, and every payment then fails until PaymentsApi restarts. Even with the leak off, 20 rps of real inserts is real load. **Never run it against production without explicit approval.** That is why there is no default target: `BASE_URL` must always be set, and every tool refuses to send anything without it. Use staging for trying things out.
- **For the leak toggle:** curl (bash version) or Windows PowerShell 5.1+.
- **For the tests:** Node 22+. No npm packages are needed.

## Configuration (load.js)

| Variable | Default | Meaning |
|---|---|---|
| `BASE_URL` | **required, no default** | PaymentsApi base URL (no `/payments`): `http://localhost:5101` staging, `http://localhost:5201` production |
| `RPS` | `20` | Requests per second, 1–200 |
| `DURATION` | `10m` | k6 duration, such as `60s`, `10m` or `1m30s` |
| `SYNTHETIC` | `false` | `true` adds `X-Synthetic: true` to each request |
| `MODE` | `demo` | `demo` or `smoke` (see below) |

A missing `BASE_URL` or any bad value stops k6 before it sends anything.

Every request is `POST {BASE_URL}/payments` with the body `{"amount":10.00,"currency":"EUR"}`.

The scenario uses `constant-arrival-rate`. It keeps the rate even when responses slow down, with up to `RPS × 20` virtual users. Each request has a 30 s timeout. The graceful stop is 35 s, longer than that timeout, so requests still in flight when the run ends finish or time out instead of being cut off. A test enforces this.

**`X-Synthetic`** marks traffic as a synthetic check. `deploy/synthetic-load.sh` sets it for post-deploy checks. PaymentsApi accepts the header but does not act on it today.

## How each response is counted

Each response is counted once in `payment_outcomes{outcome}`:

| Outcome | When | Fails the run? |
|---|---|---|
| `accepted` | 201 | no |
| `expected_failure` | 500 with title "Payment could not be processed", in **demo** mode only | no |
| `unexpected` | anything else: 400, 404, 503, any other 500, and **every** non-201 in smoke mode | yes |
| `transport_error` | no HTTP response (refused, reset, timeout) | yes |

- **Status distribution:** `payment_statuses{status}` counts 201, 400, 500, 503, 0 and "other".
- **Request duration:** `http_req_duration`, shown with p90, p95 and p99.
- **Errors stay visible:** `http_req_failed` still reports every non-201 as failed.
- **Rate actually held:** `dropped_iterations` counts requests k6 should have sent but could not, because every virtual user was busy. It is always shown next to `iterations` in the summary. **Finishing the run does not mean the target rate was reached.** The rate was held only if `dropped_iterations` is 0. Smoke mode fails the run otherwise. Demo mode reports it without failing, because exhaustion can legitimately cause drops.
- **The run never stops early.** A failed threshold makes `k6` exit with a non-zero code at the end.
- **Metric tags are bounded.** No payment id or response data is used as a tag.

## UI-T10 smoke test: 20 rps for 60 s, leak off

Run it against **staging**.

**PowerShell**

```powershell
$env:BASE_URL = 'http://localhost:5101'   # staging
.\bug-toggle.ps1 off          # skip if the admin token is not configured; the leak is off by default
$env:RPS = '20'; $env:DURATION = '60s'; $env:MODE = 'smoke'
k6 run .\load.js
```

**Bash**

```bash
BASE_URL=http://localhost:5101 RPS=20 DURATION=60s MODE=smoke k6 run ./load.js
```

The test passes when k6 exits 0. Smoke mode requires all of the following:
- 0 transport errors
- 0 unexpected responses
- every check `payment accepted`
- 0 dropped iterations

Clear the variables afterwards in PowerShell: `Remove-Item Env:BASE_URL, Env:RPS, Env:DURATION, Env:MODE`.

## Full demo (10 minutes)

The SRS demo runs against the **production** stack (5201), which this run deliberately breaks. Only do this on the demo environment, with the team's explicit go-ahead. To rehearse, use `http://localhost:5101` (staging) instead.

**PowerShell**

```powershell
$env:BASE_URL = 'http://localhost:5201'   # production demo stack: approval required
.\k6-start.ps1                 # background load at 20 rps for 10 minutes
$env:PAYMENTS_ADMIN_TOKEN = '<the token PaymentsApi was started with>'
.\bug-toggle.ps1 on            # plant the bug
# ... Sentinel detects, investigates, fixes ...
.\k6-stop.ps1
.\bug-toggle.ps1 off
```

**Bash**

```bash
export BASE_URL=http://localhost:5201   # production demo stack: approval required
./k6-start.sh
export PAYMENTS_ADMIN_TOKEN='<the token PaymentsApi was started with>'
./bug-toggle.sh on
./k6-stop.sh
./bug-toggle.sh off
```

You can also run it in the foreground with `k6 run ./load.js`; Ctrl+C stops it. For a longer or shorter demo, set `DURATION`.

### What to expect during pool exhaustion

With the leak on at the default rate of 0.05, about 1 request in 20 leaks a database connection. At 20 rps the pool of 100 is used up in roughly 100 seconds. After that:

- Requests wait up to 15 s for a connection, then return **500 "Payment could not be processed"**. They are counted as `expected_failure`.
- `http_req_duration` rises to about 15 s. k6 adds virtual users to hold the rate, up to `RPS × 20`. Past that, it records `dropped_iterations` instead of piling up more.
- `unexpected` should stay at 0. If it does not, something other than the planted bug is wrong. Postgres refusing connections ("too many clients") would show up here, for example.
- In demo mode the run passes if the only failures are the expected ones.

## Leak toggle

`bug-toggle on|off` calls `PUT {BASE_URL}/admin/leak` with the header `X-Admin-Token` and the body `{"enabled":true|false,"rate":<PAYMENTS_LEAK_RATE>}`. It then checks that the setting the app returns matches, and only then reports success.

| Variable | Default | Meaning |
|---|---|---|
| `BASE_URL` | **required, no default** | PaymentsApi base URL |
| `PAYMENTS_ADMIN_TOKEN` | (required) | Must match the `PAYMENTS_ADMIN_TOKEN` PaymentsApi was started with |
| `PAYMENTS_LEAK_RATE` | `0.05` | Fraction of requests that leak, from 0 to 1 |

Exit codes:
- **0:** done and verified.
- **1:** bad argument, missing `BASE_URL`, bad setting or missing token. No request is sent.
- **2:** 401 (wrong token), 404, 400, another status, or the app is unreachable.
- **3:** the app answered 200 but reported a different setting.

**About `PAYMENTS_ADMIN_TOKEN`**
- The token is never printed.
- The bash version passes it to curl through a private temporary header file, so it does not appear in the process list.
- Set the token in your shell only. Do not put it in a file in the repo.
- PaymentsApi only enables `/admin/leak` when it has the token itself. Without it, the endpoint returns **404** and the toggle reports that it changed nothing.
- The compose stacks pass `PAYMENTS_ADMIN_TOKEN` and `PAYMENTS_LEAK_RATE` from your `.env` to PaymentsApi.

## Shipping the bug

`bug.patch` turns the leak on by default in `LeakSwitch.cs`. `scripts/demo-ship-bug.ps1` applies it on a new branch; `tests/bug-patch.test.mjs` checks that it still fits the code.

**Why `off` needs a restart:**
- Turning the leak off stops *new* leaks only.
- Connections that already leaked stay checked out of the pool, and nothing returns them.
- To recover the pool, restart PaymentsApi.
- In the real demo, recovery comes from Sentinel's fix being deployed, which starts fresh containers.

## Stopping load

`k6-stop` stops only k6 processes whose command line contains the **absolute path of this folder's `load.js`**. `k6-start` always launches k6 that way.

- Other k6 runs are never touched, including other scripts and copies of `load.js` elsewhere.
- If nothing matches, it prints "No Sentinel demo load is running." and exits 0.
- It also removes the PID file.
- On Windows the process is stopped immediately. On Linux and macOS it gets SIGTERM, then SIGKILL after 5 s.
- In Git Bash on Windows, `k6-stop.sh` and `k6-start.sh` hand over to the PowerShell versions.

**Limitation:** `k6 run .\load.js` with a relative path cannot be told apart from other k6 runs, so `k6-stop` leaves it alone. Stop it with Ctrl+C, or start background load with `k6-start` instead.

**Why there is a start wrapper:**
- It always uses the absolute path, so the stop scripts can identify the process safely.
- It records the PID in `$env:TEMP\sentinel-demo-k6.pid` (or `${TMPDIR:-/tmp}/sentinel-demo-k6.pid`). Override the location with `SENTINEL_K6_PID_FILE`.
- k6 output goes to the matching `.log` file (and `.err.log` on Windows).
- It refuses to start a second copy, and refuses to start at all without `BASE_URL`.

`scripts/demo-reset.ps1` and `scripts/demo-reset.sh` (Dev 1) call `k6-stop` and `bug-toggle off` when they exist.

## Tests

```powershell
cd demo\tools
npm test
```

They cover:
- Configuration defaults and validation (including the required `BASE_URL`), URL building, the payload and the `X-Synthetic` header.
- How 201, 500 and other responses are counted, and the thresholds (including `dropped_iterations`).
- That the graceful stop is at least 35 s and longer than the request timeout.
- Both toggle scripts against a mock HTTP server: request shape, 401, 404, 400, 500, unreachable app, missing token, verification mismatch, and that the token never appears in any output.
- Stop targeting, using dummy processes named `k6` (copies of node) with matching, different and unrelated paths.

The tests do **not** run real k6 or a live PaymentsApi.
