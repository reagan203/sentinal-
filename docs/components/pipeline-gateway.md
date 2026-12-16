# GitHub pipeline gateway (PL-14)

`GitHubPipelineGateway` is the real `IPipelineGateway`. It opens the fix PR, dispatches workflows (the rollback) and
reads run status. It talks to the GitHub REST API directly over `HttpClient`, with no Octokit. That keeps every
request visible and lets the tests point it at a WireMock fake.

| Piece | Where |
|---|---|
| Gateway, diff path parser | `src/Sentinel.Infrastructure/GitHub/GitHubPipelineGateway.cs` |
| Options, App token provider, REST client | `src/Sentinel.Infrastructure/GitHub/GitHubClient.cs` |
| Intent records (O1) | `src/Sentinel.Infrastructure/GitHub/IdempotencyStore.cs` |
| PR title, body (SRS A.3), labels | `src/Sentinel.Infrastructure/GitHub/PullRequestBody.cs` |
| Registration | `src/Sentinel.Infrastructure/GitHub/GitHubRegistration.cs` |
| Compose overlay | `deploy/compose.github.yml` |

## Switching it on

`Sentinel:Adapters:Pipeline = Real` (in compose: the `deploy/compose.github.yml` overlay). Settings come from
environment variables only:

| Variable | Meaning |
|---|---|
| `SENTINEL_GITHUB_REPOSITORY` | `owner/name`, e.g. `reagan203/sentinal-`. Used when a `Repositories` row does not name the repository |
| `SENTINEL_GITHUB_APP_ID`, `SENTINEL_GITHUB_INSTALLATION_ID`, `SENTINEL_GITHUB_PRIVATE_KEY_PATH` | The GitHub App |
| `SENTINEL_GITHUB_TOKEN` | Development only: a fine-grained token instead of the App. It wins when set |

- The host refuses to start (ValidateOnStart) when Pipeline is Real and the repository or the credentials are
  missing.
- **App tokens.** The token provider signs an App JWT (RS256), exchanges it for an installation token and caches the
  token until 5 minutes before it expires.
- **Git workspace (PL-17).** The same provider is the workspace's git token source, so a private repository clones
  with the App's identity. Without credentials the workspace clones anonymously, as before.

## Opening the fix PR (FR-14, deep-end O1)

```text
OpenPullRequestAsync(request)
  0 branch must start with sentinel/fix- (checked again before any ref write)
  1 lock + read IdempotencyKeys "pr:{incidentKey}:{hash(baseSha + diff)}"
      result already has a PR number → return it, no GitHub call at all
  2 GET  pulls?state=open&head=owner:sentinel/fix-INC-1042
  3 commit not built yet for this attempt:
      IPatchWorkspace.CreateAsync(baseSha, diff)       (DiffPolicy + git apply, PL-17)
      GET  git/commits/{baseSha}                       → base tree
      POST git/blobs (one per added or changed file)   → blob shas; deleted files get sha null in the tree
      POST git/trees {base_tree, tree}
      POST git/commits {message "INC-1042: <title>", parents [baseSha]}
      save commitSha
  4 point the branch at the commit: POST git/refs (new) or PATCH git/refs/heads/... force=true (a new attempt)
  5 POST pulls (when none is open; a 422 "already exists" race re-reads the open PR)
  6 POST labels incident:INC-1042 (422 = exists), POST issues/{n}/labels [sentinel, incident:INC-1042]
  7 save {number, url, branch, headSha}
```

- **One key per attempt.** The contract carries no attempt number, so the key hashes the base sha and the diff. The
  same patch is the same attempt. A new patch (a retry after a failed validation) gets a new key, a new commit, a
  force-update of the fix branch, and the same open PR.
- **Step by step.** Progress is saved after each side effect. A worker that dies after creating the commit resumes
  at the ref and does not build a second commit.
- **Concurrency.** The key is held with a Postgres session advisory lock (`pg_advisory_lock(hashtextextended(key))`),
  so two workers, or a retry racing the original, run one after the other. The second one finds the result. A
  dropped connection releases the lock.
- **Only `sentinel/fix-*` is ever written.** Any other branch name is rejected before any GitHub call. Force-update
  is used only on those refs.
- **Commit messages** are `INC-1042: <title>`, with no attribution lines.

## PR title, body and labels (SRS A.3)

`PullRequestBody.Title(key, summary)`, `PullRequestBody.Build(model)` and `PullRequestBody.Labels(key)` produce:

```markdown
## Sentinel fix for INC-1042: release DB connections in ProcessPaymentAsync

**Root cause (confidence 0.91):** connections opened in ProcessPaymentAsync are not disposed (commit 9c41e2d).

**Evidence:** pool at 100% (metric e1), "Timeout acquiring database connection" x 312 (log e4), db.connect spans > 30 s (trace e9)

**Change:** 1 file, 3 lines + 1 regression test. **Sandbox:** 48 passed, 0 failed (incl. regression).

**Risk:** low; behaviour unchanged except connection lifetime. Labels: sentinel, incident:INC-1042

<!-- sentinel:remediation=c0ffee00-0000-4000-8000-000000000203 -->
```

- The orchestrator (Dev 2) builds `OpenPrRequest.Body` with `PullRequestBody.Build`.
- The hidden marker is how `cd.yml` links the merge to the remediation (PL-12). The gateway logs a warning when a
  body lacks it.

## Which repository

`OpenPrRequest.RepositoryId`, and the `repository` argument of a dispatch or a run lookup, is the id of a connected
repository or `owner/name`. Its own default branch is the base. Without one, the gateway uses `SENTINEL_GITHUB_REPOSITORY`.

## Dispatching a workflow (FR-19)

- `inputs["idempotency_key"]` is required.
- The key `dispatch:{workflow}:{idempotency_key}` records that the dispatch happened, so a double click or a retried
  job never dispatches twice.
- GitHub answers 204 with no run id. `rollback.yml` therefore has
  `run-name: "rollback ${{ inputs.image_tag }} ${{ inputs.idempotency_key }}"`, and the gateway lists the
  workflow's `workflow_dispatch` runs created since the dispatch and matches the key in `display_title`.
- It looks for up to `Sentinel:GitHub:DispatchRunLookup` (10 s). If the run has not appeared yet, the webhooks and
  the PL-15 poller pick it up anyway.
- If the worker dies between the POST and the save, a retry dispatches again. The workflow's concurrency group
  (`rollback-<key>`) and its "already on this tag" step make that harmless.

## Run status

`GET actions/runs/{id}` plus `GET actions/runs/{id}/jobs` map to `PipelineRunInfo`, the same way the webhook parser
does (PL-15):

| GitHub status | Ours |
|---|---|
| `queued`, `requested`, `pending` | Queued |
| `waiting` | Queued + conclusion `ActionRequired`. On the `production` job the UI shows "Waiting for approval in GitHub" (UI-T28) |
| `in_progress` | InProgress |
| `completed` | Completed + the conclusion (`success`, `failure`, `cancelled`, `skipped`, `timed_out`, `action_required`, `neutral`, `stale`) |

An unknown run id gives `NotFoundException`.

## Tests

| Id | Test | Where |
|---|---|---|
| PL-T33 | New fix: branch, Git Data calls, PR with every A.3 heading, the marker and both labels. Same attempt again (also two concurrent retries): zero GitHub calls, same PR. A new attempt force-updates the branch and keeps the PR. A non-fix branch is refused | `tests/Sentinel.IntegrationTests/GitHub/GitHubPipelineGatewayTests.cs` |
| PL-T34 | Dispatch posts `ref` main and every input, only once, and stores the run id. A missing key throws. GetRun maps every status and conclusion | same file |
| CT-07 | The shared contract on the real gateway, against the WireMock fake and Postgres | `tests/Sentinel.ContractTests/Contracts/GitHubPipelineGatewayContractTests.cs` |
| CT-07 live | Opens a PR on real GitHub, checks it is idempotent, then closes it and deletes the branch and label | `tests/Sentinel.IntegrationTests/GitHub/GitHubLiveTests.cs`, `Category=GitHubLive`, opt-in |

`FakeGitHub` (`tests/Sentinel.IntegrationTests/GitHub/FakeGitHub.cs`) is a stateful WireMock.Net stand-in for one
repository. It holds refs, Git Data objects, PRs, labels, dispatches and runs, and records every call. Opening a PR
starts a `payments-ci` run, as on GitHub.

```powershell
dotnet test --project tests/Sentinel.IntegrationTests --filter-class "Sentinel.IntegrationTests.GitHub.GitHubPipelineGatewayTests"
# Live, once the App exists (opens and closes a real PR):
$env:SENTINEL_GITHUB_LIVE = "1"; dotnet test --project tests/Sentinel.IntegrationTests --filter-trait "Category=GitHubLive"
```

## Cleaning up test PRs and branches

The live test closes its PR and deletes its `sentinel/fix-LIVE-*` branch and its label itself. If a run was
interrupted, list what is left and remove it yourself:

```powershell
gh pr list --repo reagan203/sentinal- --label sentinel --state open
gh pr close <number> --repo reagan203/sentinal- --delete-branch
gh api repos/reagan203/sentinal-/git/matching-refs/heads/sentinel/fix-LIVE --jq '.[].ref'
```
