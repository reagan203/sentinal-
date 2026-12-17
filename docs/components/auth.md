# Authentication and roles (PL-06)

Owner: Dev 1. Code: `src/Sentinel.Api/Auth/AuthSetup.cs`, `src/Sentinel.Api/Controllers/AuthController.cs`,
`src/Sentinel.Infrastructure/Auth/UserAccounts.cs`. Requirement: FR-25 (seeded users, JWT, Approver and Viewer).

## Users

Created by `dotnet run --project src/Sentinel.Api -- seed` (idempotent) with the password in `SENTINEL_SEED_PASSWORD`
(the dev value is in `.env.example`; never commit a real one):

| Email | Name | Role | Id |
| --- | --- | --- | --- |
| approver@acme.test | Asha Approver | Approver | `15e00000-0000-4000-8000-000000000001` |
| viewer@acme.test | Victor Viewer | Viewer | `15e00000-0000-4000-8000-000000000002` |

## Accounts (PL-22, PL-24)

| Route | Who | What |
| --- | --- | --- |
| `POST /auth/register` | anyone | Creates a **Viewer** and returns a token. 409 when the email has an account; 10 per minute per IP |
| `POST /auth/password` | any signed-in user | Changes your own password, ends every session of the account and returns a new token. A wrong current password is a 400 field error |
| `GET /users` | Approver | Paged list of accounts |
| `POST /users` | Approver | Creates an account with any role and returns a temporary password |
| `PATCH /users/{id}` | Approver | Changes another user's `role`, or turns the account off and on with `disabled`. 409 for your own, so an Approver always remains |
| `POST /users/{id}/reset-password` | Approver | Replaces another user's password with a temporary one. 409 for your own |

Sign-up is on by default. `SENTINEL_REGISTRATION_ENABLED=false` turns it off in compose (the setting is
`Sentinel:Auth:RegistrationEnabled`), and `Sentinel__Auth__RegistrationEmailDomains__0=acme.test` limits it to a domain.
The email address is not verified, so the domain limit alone does not prove who signed up. A Viewer can read all incidents
and evidence: turn sign-up off on a server that strangers can reach. An Approver can change both on the Settings page; what
is saved there wins over the environment ([settings.md](settings.md)).

**Temporary passwords.** Sentinel sends no email, so the Approver passes the password on. The response shows it once; only
its hash is stored. Until the user replaces it, `mustChangePassword` is true and everything except `/auth/*` answers 403
(`UseTemporaryPasswordGate`). The dashboard takes the user straight to the password page.

**Sessions end at once.** The token carries the account's `TokenVersion`. Every authenticated request reads the user row and
answers 401 when the account is off, its role changed, or its version moved on. A new password, a reset, a role change
and turning the account off all end the user's sessions, and `Hubs/UserConnections.cs` closes their open SignalR
connections. Signing in to an account that is off answers 403, and only when the password is right.

Passwords are hashed with ASP.NET Core Identity's `PasswordHasher<User>` (PBKDF2), without the Identity stack.
An unknown email still runs one hash verification, so it takes as long as a wrong password.

## Tokens and schemes

| Scheme | Credential | Accepted on |
| --- | --- | --- |
| `Bearer` (JWT, default) | `POST /api/v1/auth/login` | everything except ingest; required by the fallback policy |
| `CollectorToken` | `Sentinel__Ingest__CollectorToken` (Collector's `COLLECTOR_TOKEN`) | `POST /api/v1/ingest/otlp/{logs,traces}` only |
| `PipelineToken` | `SENTINEL_PIPELINE_TOKEN` | `POST /api/v1/deployments`, `GET /api/v1/deployments/{id}/verification` only (PL-16 opts in) |

JWT: HS256 with `SENTINEL_JWT_KEY` (startup fails if it is shorter than 32 bytes), issuer `sentinel`, audience
`sentinel-web`, claims `sub`, `name`, `email`, `role`, lifetime **8 hours** (a demo convenience so nobody is logged out
mid-demo; there are no refresh tokens), clock skew 30 s. Token comparisons for the shared-secret schemes use
`CryptographicOperations.FixedTimeEquals`.

## Authorization

- Fallback policy: every endpoint needs an authenticated JWT user unless it says otherwise.
- Anonymous: `POST /auth/login` (rate limited to 30 per minute per IP, then 429), `POST /auth/register`, `/health`, `/version`,
  `/openapi/v1.json` and `/scalar` (Development only), the Development-only replay endpoint, and
  `POST /webhooks/github` (PL-15 protects it with the HMAC signature).
- **Approver** is required on every POST/PUT/PATCH/DELETE. `ApproverWritesConvention` adds the policy to each write
  action by convention, so a route added later is covered without anyone remembering; only `[AllowAnonymous]` actions
  and actions that declare their own scheme (ingest, pipeline, `POST /auth/password`) are skipped.
- **Viewer** can read everything.
- 401 and 403 are `application/problem+json` (`ProblemAuthorizationResultHandler`).

## SignalR

`IncidentHub` is `[Authorize]`. Browsers cannot set headers on WebSockets, so the JWT is also read from the
`access_token` query string for paths under `/hubs`:

```ts
new HubConnectionBuilder().withUrl("/hubs/incidents", { accessTokenFactory: () => token })
```

## Getting a token in PowerShell

```powershell
$login = Invoke-RestMethod -Method Post http://localhost:8080/api/v1/auth/login -ContentType application/json `
  -Body (@{ email = "approver@acme.test"; password = $env:SENTINEL_SEED_PASSWORD } | ConvertTo-Json)
$h = @{ Authorization = "Bearer $($login.accessToken)" }
Invoke-RestMethod http://localhost:8080/api/v1/auth/me -Headers $h
```

## Tests

| Id | Test |
| --- | --- |
| PL-T16 | `Login_SeededUsers_IssueJwtWithRoleAndWrongPasswordIs401`: decodes the JWT (issuer, audience, HS256, role) and calls /auth/me |
| PL-T17 | `EveryWriteEndpoint_ViewerGets403_AnonymousGets401`: enumerates `EndpointDataSource`, so new write routes are covered automatically |
| - | anonymous reads and hub negotiate get 401; health/version are public; the pipeline token is rejected on ordinary routes |
| PL-22 | `AccountApiTests`: sign-up, password change, user list and roles; `ReadApiTests` covers incident search |
| PL-24 | `AccountApiTests`: turning an account off, password reset, users created by an Approver |

Integration tests mint tokens with `SentinelApiFactory.CreateClientAs(UserRole.Viewer | Approver)`.
