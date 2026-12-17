# Settings page (PL-25)

Owner: Dev 1 (the page itself: Dev 3). Code: `src/Sentinel.Infrastructure/Settings`,
`src/Sentinel.Api/Controllers/SettingsController.cs`, `frontend/sentinel-web/src/features/settings`.

An Approver opens **Settings** from the account menu to see how each integration runs and to change it. Saved changes
apply when the API and the worker restart; the page says which of the two still has to.

| Route | Who | What |
| --- | --- | --- |
| `GET /settings` | Approver | Every setting with its saved and running value, which secrets are set, and each process's health checks |
| `PATCH /settings` | Approver | Saves all changes or none. `value: null` goes back to the environment's value. A 400 names each refused setting |

## What can be changed

`SettingsCatalog` is an allow-list: simulated or real mode for telemetry, recovery checks, reading code, pull requests,
the sandbox and the AI model; the Prometheus address; the GitHub repository, branch, App ID and installation ID; sandbox
limits (they can only be lowered); the AI provider and models; and who may sign up.

Not on the page, on purpose:

- **Secrets.** The page shows whether each is set, and the variable's name. Their values stay in the environment.
- **Addresses that secrets are sent to** (GitHub's and the AI vendors' endpoints) and the Docker endpoint. Changing one
  from a browser would hand the secret, or the machine, to someone else.
- **The Store and Events adapters.** The fakes would lose incidents.

## How it works

1. Saved values are rows in `Settings`. Each process reads them once, first thing at start, and puts them on top of
   `appsettings` and the environment (`AddSavedSettingsAsync`). So a saved value wins over `.env`.
2. The API cannot see the worker's environment. Both write a row in `HostReports` at start and every 30 s (every 5 s in the first minute): their values,
   which secrets are set, and their health checks. A process that is silent for 90 s is shown as not running.
3. Switching something to Real is refused while the worker lacks what it needs (the provider's API key, a GitHub
   sign-in, or Docker). Without that check the worker would stop at its next start.

In compose the worker gets the GitHub credentials from `compose.github.yml` and the AI keys from `compose.ai.yml`. Start
with those files too, or the page reports these secrets as missing even when `.env` has them.

The demo reset keeps both tables.

## Restarting

```powershell
docker restart sentinel-sentinel-api-1 sentinel-sentinel-worker-1
```

## When a saved value causes trouble

Set `SENTINEL_SAVED_SETTINGS=false` in `.env` and start the stack again: both processes ignore what was saved
(`Sentinel:Settings:Enabled`). Correct the value on the page, then set it back to `true`. A container only gets a changed
variable when it is created again, so use `docker compose ... up -d`, not `docker restart`.

When the database cannot be reached for 15 s at start (`Sentinel:Settings:LoadTimeout`), the worker stops, because it
might otherwise run a live pipeline that was set to simulated; Docker starts it again. The API starts with its own
environment and with sign-up off, so `/health` can report the problem. Restart it once the database is back.

## Tests

| Id | Test |
| --- | --- |
| PL-T44 | `SettingsApiTests`: Approver only, no secret in the response, a saved value wins after a restart and can be taken back, refused values, real modes, reports, database down |
| PL-T45 | `SettingsCatalogTests`: no secret or endpoint in the list, defaults and names match the code that reads them, order of the sign-up domains |

```powershell
dotnet test tests/Sentinel.IntegrationTests --filter "Id=PL-T44"
dotnet test tests/Sentinel.UnitTests --filter "Id=PL-T45"
```
