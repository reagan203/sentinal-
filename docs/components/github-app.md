# GitHub App and the real repository reader (PL-11)

Sentinel acts on GitHub as a GitHub App, never as a person. The App's installation token is how the worker reads
code (this page), opens fix PRs and dispatches workflows ([pipeline-gateway.md](pipeline-gateway.md)). The
webhook side is in [webhooks.md](webhooks.md).

| Piece | Where | Switch |
|---|---|---|
| `GitHubRepositoryReader` (real `IRepositoryReader`, FR-09) | `src/Sentinel.Infrastructure/GitHub/GitHubRepositoryReader.cs` | `Sentinel:Adapters:Repository = Real` |
| `IRepositoryAccessCheck` (FR-02 check on connect) | same file; `NoRepositoryAccessCheck` when Fake | same |
| `GitHubTokenProvider` (App JWT, installation token cache) | `src/Sentinel.Infrastructure/GitHub/GitHubClient.cs` | `SENTINEL_GITHUB_*` |
| `GitHubApiClient` (REST, headers, rate limits) | same file | `Sentinel:GitHub:ApiBaseUrl` (tests point it at WireMock) |

**Assumption.** The demo app lives in this repository under `demo/PaymentsApi` (SRS 1.2: one GitHub repository).
A `repoId` is a `Repositories.Id`; the row names owner, name and default branch. A repoId that is not in the table
falls back to `SENTINEL_GITHUB_REPOSITORY` and `Sentinel:GitHub:BaseBranch` (`main`).

I used the thin REST client from PL-14 instead of Octokit (the playbook's suggestion): it is already in the code,
it is a few dozen lines, the same client serves the gateway and the reader, and it adds no package.

## Setting up the App

The steps, with the exact clicks, are in [manual-steps.md](../handover/manual-steps.md) section 7. In short: create
the App, give it these repository permissions and nothing else (NFR-S1, least privilege), install it on this one
repository only, save the private key outside the repo, and put the ids in `.env`.

| Permission | Why |
|---|---|
| Contents: Read and write | Read files and history (this reader); push `sentinel/fix-*` branches through the Git Data API. Branch protection stops pushes to `main`. |
| Pull requests: Read and write | Open, find and label the fix PR. |
| Actions: Read and write | Dispatch `rollback.yml`, read run and job status. |
| Metadata: Read | Mandatory for every App. |

Events: Workflow run, Workflow job, Pull request. The App must not be in any branch-protection bypass list.

| Variable | Used for |
|---|---|
| `SENTINEL_GITHUB_REPOSITORY` | `owner/name`, the fallback repository |
| `SENTINEL_GITHUB_APP_ID` | the JWT's `iss` |
| `SENTINEL_GITHUB_INSTALLATION_ID` | `POST /app/installations/{id}/access_tokens` |
| `SENTINEL_GITHUB_PRIVATE_KEY_PATH` | the `.pem` (compose mounts `GITHUB_APP_KEY_FILE` as a secret) |
| `SENTINEL_GITHUB_TOKEN` | development only: a fine-grained token instead of the App; wins when set |
| `SENTINEL_GITHUB_WEBHOOK_SECRET` | HMAC of webhook deliveries (PL-15) |

Starting the worker with `Repository = Real` and none of the credentials fails at startup (ValidateOnStart).
`deploy/compose.github.yml` turns on Repository and Pipeline = Real in the worker.

## Token lifecycle

1. The provider signs an App JWT with RS256 and the private key: `iat` = now - 60 s (clock drift), `exp` = now + 9 min
   (GitHub allows 10), `iss` = App id.
2. It exchanges the JWT for an installation token (`POST /app/installations/{id}/access_tokens`, valid for an hour).
3. The token is cached and reused until 5 minutes before `expires_at`, then refreshed. A `SemaphoreSlim` makes sure
   concurrent callers trigger one exchange. Time comes from `IClock`, so PL-T22 drives expiry with a `ManualClock`.
4. Every REST call carries the installation token. The JWT only ever goes to the token endpoint.

The same provider is the git workspace's token source (PL-17), so the sandbox clone uses the same identity.

## What the reader does

| Method | GitHub calls | Notes |
|---|---|---|
| `GetFileAsync(repoId, path, ref)` | `GET /repos/{o}/{r}/contents/{path}?ref=` | null on 404, for a directory, or for a path with `.`/`..` segments (never sent). Files over 1 MB come back without content; then `GET /git/blobs/{sha}`. Returns the git blob sha. |
| `GetRecentCommitsAsync(repoId, count)` | `GET /commits?sha={branch}&per_page=n`, then `GET /commits/{sha}` per commit | count capped at 30; details fetched 4 at a time; newest first; changed paths from `files[].filename`. |
| `GetCommitDiffAsync(repoId, sha)` | `GET /commits/{sha}` with `Accept: application/vnd.github.diff` | sha must be 4 to 64 hex characters, so nothing else can be spliced into the path. |

**FR-02.** With Repository = Real, `POST /api/v1/projects/{id}/repositories` first checks that the installation can
read `owner/name` (`GET /repos/{o}/{r}`). If it cannot, the answer is 400 problem+json with a reason and nothing is
saved. With Repository = Fake there is no check.

## Rate limits

An installation gets 5,000 requests an hour; one investigation reads a handful of files and up to 31 commit calls.
When GitHub answers 429, or 403 with `Retry-After` or with `x-ratelimit-remaining: 0`, the client waits as told
(`Retry-After`, else until `x-ratelimit-reset`) and retries once, but only if the wait is at most 10 s. A longer
wait fails the call with a `GitHubApiException`; the job queue retries the job with backoff, which is the right place
for long waits (no `Task.Delay` for long timers). A 403 without those headers is a permission problem and is never
retried.

## Rotating the key after the event

1. GitHub → Settings → Developer settings → GitHub Apps → the App → **Generate a private key**.
2. Point `GITHUB_APP_KEY_FILE` / `SENTINEL_GITHUB_PRIVATE_KEY_PATH` at the new `.pem` and restart the worker.
3. Delete the old key on the same page. Old installation tokens die within the hour by themselves.
4. Also rotate the webhook secret (`scripts/new-secrets.ps1` prints a fresh one) and update it in the App's settings.
5. Check that no key ever reached git: `git grep -n "BEGIN RSA"` and `git grep -n "BEGIN PRIVATE KEY"` print nothing.

## Webhooks during development

GitHub cannot reach a laptop. While developing, relay deliveries with smee.io (`npx smee-client --url
https://smee.io/<channel> --target http://localhost:8080/api/v1/webhooks/github`); for the demo, a cloudflared quick
tunnel plus `scripts/set-webhook-url.ps1`. The 5 s polling fallback (PL-15) keeps the pipeline view moving if the
relay drops.

## Tests

| Test | Id | What it pins |
|---|---|---|
| `GitHubRepositoryReaderTests.InstallationToken_ManyCalls_OneExchange_RefreshedFiveMinutesBeforeExpiry` | PL-T22 | one exchange for many calls; still cached at expiry - 6 min; refreshed at - 4 min; JWT alg, iss, iat, exp and RS256 signature; API calls use the installation token |
| `GitHubRepositoryReaderTests.GetFile_RepositoryRow_UsesItsOwnerNameAndDefaultBranch` | PL-T23 | repoId resolves through Repositories, ref = the row's default branch |
| `GitHubRepositoryReaderTests.GetFile_LargeFileDirectoryAndTraversal_BlobApiOrNull` | PL-T23 | > 1 MB via blobs; directory and `..` give null; traversal never reaches GitHub |
| `GitHubRepositoryReaderTests.GetRecentCommits_CountOverCap_AskedFor30_RateLimitRetriedOnce` | PL-T23 | cap 30; a 429 with Retry-After is retried once |
| `GitHubRepositoryReaderTests.GetCommitDiff_AsksForDiffMediaType_RejectsNonHexSha` | PL-T23 | diff media type; sha validation |
| `GitHubRepositoryReaderTests.RateLimitWait_Headers_RetryAfterOrResetOrNone` | PL-T23 | header parsing |
| `GitHubRepositoryReaderTests.ConnectRepository_RepositoryReal_VerifiesInstallationCanReadIt` | PL-T23 | FR-02: 201 for a readable repo, 400 problem+json otherwise |
| `GitHubRepositoryReaderContractTests` (4 tests) | CT-04, CT-05 | the shared contract on the real reader, WireMock GitHub serving the INC-1042 repository fixture |
| `GitHubRepositoryReaderLiveContractTests` (4 tests) | CT-04, CT-05 | the same against real GitHub; opt-in (`Category=GitHubLive`, `SENTINEL_GITHUB_LIVE=1`) |

```powershell
dotnet test --project tests/Sentinel.IntegrationTests --filter-class "Sentinel.IntegrationTests.GitHub.GitHubRepositoryReaderTests"
dotnet test --project tests/Sentinel.ContractTests --filter-class "Sentinel.ContractTests.Contracts.GitHubRepositoryReaderContractTests"
# Live, once the App exists and PaymentsApi is pushed (read-only):
$env:SENTINEL_GITHUB_LIVE = "1"; dotnet test --project tests/Sentinel.ContractTests --filter-trait "Category=GitHubLive"
```

The WireMock GitHub (`tests/Sentinel.IntegrationTests/GitHub/FakeGitHubRepository.cs`) is built from the fixture,
not recorded from github.com: there is no pushed repository to record yet. Its response shapes follow GitHub's REST
documentation (contents with base64 wrapped at 60 characters, `encoding: none` for large files, commit `files[]`,
the diff media type).
