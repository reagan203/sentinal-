# Let Sentinel fix another service

Sentinel investigates and diagnoses every service it gets telemetry from. To also write, test and ship a fix, it needs
to know where the service's code is and how it is tested and deployed. An Approver enters that on **Services > Fix
settings**; until it is complete the card says what is missing, and an incident that needs a code fix is escalated with
the same list.

| Setting | Example (payments-api) | What Sentinel does with it |
|---|---|---|
| Repository (on **Edit**) | `reagan203/sentinal-` | Reads the code, opens the pull request, starts the rollback. The GitHub App must be installed on it |
| Code folder | `demo/PaymentsApi` | Copied into the sandbox. `.` is the whole repository |
| Folders a fix may change | `src, tests` | A patch that touches anything else is refused twice: by the engine and by the sandbox |
| Sandbox image | `sentinel-sandbox-payments:current` | Builds and tests the fix without internet |
| Test database | `Payments` | The tests get `ConnectionStrings__Payments` and `DATABASE_URL` for a throwaway Postgres. Empty: no database is started |
| CI workflow | `payments-ci` | The `name:` of the workflow that tests the pull request |
| Deployment workflow | `payments-cd` | The `name:` of the workflow that deploys `main` to staging, then production |
| Rollback workflow file | `rollback.yml` | The file name. Empty: a rollback cannot be proposed |

Names of build, package and lock files stay off limits in every service (`PatchPolicy`, `DiffPolicy`), whatever the
folders are.

## 1. Build the sandbox image

For a .NET service with a solution file in its code folder and `packages.lock.json` files:

```powershell
.\scripts\build-sandbox-image.ps1 -Source C:\src\orders\services\orders -Repository sentinel-sandbox-orders
```

Use `sentinel-sandbox-orders:current` as the sandbox image. Build it again whenever a package changes.

For another language, build your own image named `sentinel-sandbox-<name>` on the machine where the worker runs. It needs:

- every dependency inside the image, because the sandbox has no internet;
- an executable `/sandbox/run-tests.sh` that goes to `/work/$SANDBOX_PROJECT_DIR`, builds, runs the tests, writes
  `*.trx` files to `/work/TestResults`, and exits non-zero on failure;
- no need for root: it runs as user 10001 with a read-only file system, and only `/work` and `/tmp` are writable.

## 2. Workflows in the service's repository

Copy `ci.yml`, `cd.yml` and `rollback.yml` from this repository and change the names, paths and ports. Sentinel depends
on these parts:

- **CI** runs on the pull request.
- **Deployment** runs on the push to `main`. Its production job is called `production` and uses a GitHub Environment
  with a required reviewer. After each deployment it runs `deploy/report-deployment.sh` with `SERVICE_ID` set to the
  service's name or id, and between staging and production it waits for `deploy/sentinel-gate.sh`.
- **Rollback** is a `workflow_dispatch` with the inputs `image_tag`, `environment`, `idempotency_key` and
  `incident_key`. Its `run-name` contains `${{ inputs.idempotency_key }}`; that is how Sentinel recognises the run, also
  when it fails.

Point the GitHub App's webhook at Sentinel as in [github-app.md](github-app.md). A run or pull request in another
repository than the service's own never moves its incidents, even when the branch has the same name.

## 3. Enter the settings

On the Services page, or with the API:

```powershell
$body = @{ delivery = @{ codePath = 'services/orders'; patchFolders = @('app', 'tests'); sandboxImage = 'sentinel-sandbox-orders:current'
  ciWorkflow = 'orders-ci'; cdWorkflow = 'orders-cd'; rollbackWorkflow = 'orders-rollback.yml' } } | ConvertTo-Json -Depth 4
Invoke-RestMethod -Method Patch "http://localhost:8080/api/v1/services/$id" -Headers @{ Authorization = "Bearer $token" } -ContentType 'application/json' -Body $body
```

`delivery` is stored as a whole: a field that is left out is cleared.

## When a deployment fails

The incident moves to Escalated with the reason and a link to the run. Then either:

- re-run the failed jobs in GitHub: the incident goes back to where it was and carries on; or
- close the incident. If the problem is still there, the next detection opens a new one.

The same happens when a rollback fails, when the fix pull request is closed without merging, and when GitHub refuses to
open it.

## Limits

- One GitHub App installation is used for all repositories.
- With the recorded AI answers (`SENTINEL_LLM_ADAPTER=Fake`) the only patch there is belongs to
  PaymentsApi. Another service needs the real model.
