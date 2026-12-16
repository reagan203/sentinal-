# Manual steps for Reagan (Dev 1)

These steps need your GitHub account, your Windows settings or admin rights, so I did not do them. They are in
the order to do them. Repo: `reagan203/sentinal-`. Run commands in PowerShell unless a step says otherwise.

## 1. Push access from this laptop (blocks everything else)

`git push` fails for two reasons. The SSH key is not loaded in the agent. And `gh` is logged in as
`reaganmwangi-sys`, not `reagan203`.

```powershell
Get-Service ssh-agent | Set-Service -StartupType Automatic    # admin PowerShell
Start-Service ssh-agent
ssh-add $HOME\.ssh\id_ed25519
git config --global core.sshCommand "C:/Windows/System32/OpenSSH/ssh.exe"
ssh -T -p 443 git@ssh.github.com          # expect: "Hi reagan203! You've successfully authenticated"
```

```powershell
gh auth logout --hostname github.com
gh auth login --hostname github.com --git-protocol ssh --web     # sign in as reagan203
gh auth status
```

**Push the work.** Local `main` holds J-01..J-06, PL-01, PL-03..PL-10, PL-12..PL-18 and this handover. CLAUDE.md says never to
push to main yourself, so put the commits on a branch and open a PR:

```powershell
git push -u origin main:refs/heads/platform
gh pr create --repo reagan203/sentinal- --base main --head platform --title "Platform: J-01..J-06, PL-01, PL-03..PL-10, PL-12..PL-18" --body-file docs/handover/day2-pl.md
```

If the remote `main` is still empty (no commits at all), GitHub cannot open a PR against it. In that case push
`main` once, as the repo's initial commit, before you turn on branch protection: `git push -u origin main`.

## 2. Repository settings (Step 0.7, about 10 min)

**Done 5 Dec 2026** (public; collaborators Varun-51 and Katee-Fidel invited with Write, invitations pending until
they accept; read-only default workflow token; fork PR approval for all external contributors; secret scanning and
push protection; squash-only merges with head-branch deletion; the five labels).

GitHub → `reagan203/sentinal-` → **Settings**:

1. **Make the repo public** (decision of 4 Dec 2026 in DEV1-PLAYBOOK.md; ADR 0005 not written yet). General → Danger zone → Change repository
   visibility → Public. Do this before step 4: required reviewers and branch protection need a public repo on the
   free plan.
2. **Collaborators.** Collaborators → Add people → Dev 2 and Dev 3, role **Write**.
3. **Actions (S6).** Actions → General:
   - Fork pull request workflows from outside collaborators → "Require approval for all external contributors".
   - Workflow permissions → "Read repository contents and packages permissions".
4. **Code security.** Code security → Secret scanning → Enable. Push protection → Enable.
5. **Merge button.** General → Pull Requests:
   - tick only "Allow squash merging";
   - untick merge commits and rebase merging;
   - tick "Automatically delete head branches".
6. **Labels** (FR-14):

```powershell
$repo = "reagan203/sentinal-"
gh label create sentinel --repo $repo --color 5319e7 --description "PR opened by Sentinel"
gh label create "incident:INC-1042" --repo $repo --color d93f0b
gh label create dev1-platform --repo $repo --color 0e8a16
gh label create dev2-ai --repo $repo --color 1d76db
gh label create dev3-ui --repo $repo --color fbca04
```

## 3. Branch protection (after the first CI run of `backend-ci`)

**Done 5 Dec 2026.** `backend-ci` ran green on main (manual dispatch, run 47493854753). `main` now requires the
`build-test` and `openapi-lint` checks from GitHub Actions (strict), 1 approving review with stale reviews
dismissed, linear history, no force pushes, no deletion. `enforce_admins` is off, so you can still push or merge as
admin. The path-filter caveat below applies: a PR that touches only `frontend/**`, `demo/**` or docs does not run
`backend-ci`, so its required checks stay "Expected" and only an admin can merge it.

Wait until `backend-ci / build-test` has run once on the PR from §1, so the check name exists. Then:

```powershell
$repo = "reagan203/sentinal-"
@'
{ "required_status_checks": { "strict": true, "contexts": ["backend-ci / build-test"] },
  "enforce_admins": false,
  "required_pull_request_reviews": { "required_approving_review_count": 1, "dismiss_stale_reviews": true },
  "restrictions": null, "required_linear_history": true, "allow_force_pushes": false, "allow_deletions": false }
'@ | gh api -X PUT "repos/$repo/branches/main/protection" --input -
```

Add `frontend-ci / build` and `payments-ci / build-test` to `contexts` once those workflows have run.
**Watch out:** all three workflows use path filters. A required check whose workflow did not run (e.g. a docs-only
PR) stays "Expected" and blocks the merge. Either merge such PRs as admin, or drop the `paths:` filters from the
workflows that are required. While you work alone you cannot approve your
own PR: either merge with admin rights (`enforce_admins` is false), or set `required_approving_review_count` to 0
until Dev 2 and Dev 3 have joined.

## 4. GitHub environments (PL-12, Day 2, about 10 min)

**Done 5 Dec 2026, except the secret.** `staging`, `production` (required reviewer reagan203, wait 0, self-review
allowed) and `production-rollback` exist, each limited to `main`; the `SENTINEL_URL` and `PAYMENTS_SERVICE_ID`
variables are set. **Still yours:** the `SENTINEL_TOKEN` secret in each environment, because its value is
`SENTINEL_PIPELINE_TOKEN` from your `.env`, which I never read. `gh secret set` prompts for the value, so it never
lands in your shell history:

```powershell
foreach ($e in 'staging', 'production', 'production-rollback') { gh secret set SENTINEL_TOKEN --env $e --repo reagan203/sentinal- }
```

Settings → **Environments**:

- **New environment `staging`.** No reviewers. Deployment branches and tags → Selected branches → `main`.
  Environment secrets → `SENTINEL_TOKEN` (= `SENTINEL_PIPELINE_TOKEN`): cd.yml reports staging deployments and runs
  the gate with it.
- **New environment `production`.**
  - Required reviewers → you (the Approver account). Wait timer 0.
  - Deployment branches → `main`.
  - Leave "Prevent self-review" off while you test alone.
  - Environment secrets → Add secret `SENTINEL_TOKEN`, value = your `SENTINEL_PIPELINE_TOKEN`.
- **New environment `production-rollback`.** No reviewers (the approval happens in Sentinel, FR-19). Branches
  `main`. Same `SENTINEL_TOKEN` secret.
- Settings → Secrets and variables → Actions → **Variables** tab:
  - `SENTINEL_URL` = `http://localhost:8080`
  - `PAYMENTS_SERVICE_ID` = `5e6d0a2b-0000-4000-8000-000000000101` (the seeded service id)

Check: after PL-12, a production deploy must stop at "Waiting for review" in the GitHub UI.

## 5. WSL2 self-hosted runner (PL-13, Day 2, about 20 min)

This changes Windows and WSL settings, so it is yours to do. In Windows PowerShell:

```powershell
@"
[wsl2]
networkingMode=mirrored
memory=10GB
"@ | Set-Content $HOME\.wslconfig
wsl --shutdown
wsl -d Ubuntu-24.04
```

Inside Ubuntu:

```bash
printf "[boot]\nsystemd=true\n" | sudo tee /etc/wsl.conf    # then exit, run `wsl --shutdown`, reopen Ubuntu
docker version                                              # must work via Docker Desktop's WSL integration
sudo apt-get update && sudo apt-get install -y jq curl
```

Then add the runner:
1. GitHub → Settings → Actions → Runners → **New self-hosted runner** → Linux x64.
2. Run the download lines and the `./config.sh` line it shows, adding
   `--labels sentinel-demo --name sentinel-laptop --unattended`.
3. Install and start it as a service: `sudo ./svc.sh install && sudo ./svc.sh start`.

Docker Desktop → Settings → Resources → WSL integration → enable **Ubuntu-24.04**.

Check: `gh api repos/reagan203/sentinal-/actions/runners --jq '.runners[] | {name,status}'` shows the runner as
`online`.

## 6. Docker Desktop resources

Settings → Resources: give Docker at least 8 GB of memory. The Day 2 stack runs Postgres, Prometheus, the Collector,
two PaymentsApi stacks, Sentinel and sandbox containers at the same time.

## 7. GitHub App (the last step of PL-11: the code is done, it needs the App)

GitHub → your avatar → Settings → **Developer settings** → GitHub Apps → **New GitHub App**:

1. Name `sentinel-reagan203`. Homepage URL = the repo URL.
2. **Webhook URL.** Go to https://smee.io → Start a new channel → paste the channel URL.
3. **Webhook secret.** Generate one, keep it for step 7, and paste it:
   `[Convert]::ToBase64String((1..48 | % { Get-Random -Max 256 }))`
4. **Repository permissions.**
   - Contents: Read and write
   - Pull requests: Read and write
   - Actions: Read and write
   - Metadata: Read
   - Nothing else.
5. **Subscribe to events.** Workflow run, Workflow job, Pull request.
6. **Create GitHub App**, then **Generate a private key**. Save the `.pem` outside the repo, e.g.
   `C:\Users\reagan\.sentinel\github-app.pem`.
7. **Install App** → Only select repositories → `sentinal-`. The installation id is the number at the end of the
   installation's settings URL.
8. Add to `.env` (never commit it; I never read or write that file):

```text
SENTINEL_GITHUB_REPOSITORY=reagan203/sentinal-
SENTINEL_GITHUB_APP_ID=<app id from the App's General page>
SENTINEL_GITHUB_INSTALLATION_ID=<installation id>
GITHUB_APP_KEY_FILE=C:\Users\reagan\.sentinel\github-app.pem               # for docker compose (mounted as a secret)
SENTINEL_GITHUB_PRIVATE_KEY_PATH=C:\Users\reagan\.sentinel\github-app.pem  # for dotnet run on the host
SENTINEL_GITHUB_WEBHOOK_SECRET=<the secret from step 3>
```

9. Confirm the App is **not** in any branch-protection bypass list (Settings → Branches → the `main` rule).

10. **Relay webhooks to the laptop (PL-15).** While developing, run the smee client (an npx download, so yours to
    start):

```powershell
npx smee-client --url https://smee.io/<channel> --target http://localhost:8080/api/v1/webhooks/github
```

   For the demo, a cloudflared quick tunnel is steadier. `cloudflared` is an install
   (`winget install --id Cloudflare.cloudflared -e`). Then repoint the App without opening GitHub settings:

```powershell
cloudflared tunnel --url http://localhost:8080
.\scripts\set-webhook-url.ps1 https://<random>.trycloudflare.com
```

11. **Run the worker against real GitHub (PL-14).** Add the overlay on top of the Sentinel stack:

```powershell
docker compose -f deploy/compose.sentinel.yml -f deploy/compose.github.yml --env-file .env up -d --wait
```

12. **Live check (opt-in).** This opens a real PR on the repo, checks it is idempotent, then closes it and deletes
    the branch and label:

```powershell
$env:SENTINEL_GITHUB_LIVE = "1"; dotnet test --project tests/Sentinel.IntegrationTests --filter-trait "Category=GitHubLive"
```

13. **Reader live check (PL-T23, read-only).** CT-04/CT-05 on the real `GitHubRepositoryReader` against the repo.
    Needs Dev 3's PaymentsApi pushed (at least three commits on `main`, `demo/PaymentsApi/src/Services/PaymentProcessor.cs`
    present):

```powershell
$env:SENTINEL_GITHUB_LIVE = "1"; dotnet test --project tests/Sentinel.ContractTests --filter-trait "Category=GitHubLive"
```

The PL-11 code (real `IRepositoryReader`, the FR-02 access check on `POST /projects/{id}/repositories`, rate-limit
handling) is merged and tested against a WireMock GitHub (PL-T22, PL-T23, CT-04/CT-05 on the real reader). The
overlay in step 11 turns it on in the worker (`Sentinel__Adapters__Repository: Real`). Steps 12 and 13 are the only
PL-11 checks left, and they need this App.

## 7b. Real sandbox (PL-17)

The sandbox adapter defaults to `Fake`. To run fixes in the Docker sandbox, build the image:

```powershell
.\scripts\build-sandbox-image.ps1
```

Then set `SANDBOX_ADAPTER=Real` and `SENTINEL_REPO_URL` in `.env`. The worker must be able to read the repo: it is
public after §2, or reachable with the App token after §7. The worker mounts the Docker socket; the sandbox
container never gets it.

## 8. Decisions for the team

- **Verify.XunitV3** (snapshot tests, Dev 2). Version 33 needs a sponsorship or licence declaration
  (`Verify_SponsorshipLicenseIgnored`), so I left it out of `Directory.Packages.props`. Dev 2 should decide whether
  to sponsor it, pin an older version, or skip snapshots.
- **ITelemetryQuery environment parameter.** Adding `environment` to the contract is a shared change that needs
  all three of you to approve. Until then the real adapter uses `Sentinel:Prometheus:DefaultEnvironment`.
- **Repeat `POST /deployments` returns 200.** The first report is 201; a repeat for the same run and environment
  returns the stored deployment with 200. The contract only declares 201, so the action does not declare 200 either
  (CT-14 compares them). Adding 200 to `contracts/openapi.yaml` is a shared change for all three of you.
- **Shared changes I already made** (review them in the PR):
  - the PR URLs in `fixtures/inc-1042/events.json` now use `example-org/sentinel-demo`;
  - the Humanizer 3.0.10 pin in `Directory.Packages.props`;
  - `tests/Sentinel.ContractTests/ct14-pending.json` is now empty (every contract route is implemented);
  - the CT-07 base class `PipelineGatewayContract.cs` sends a real one-line diff instead of the word "diff", which
    the real gateway rejects. No change to `src/Sentinel.Domain`, `src/Sentinel.Contracts` or `contracts/`.

## 9. Optional local tools

These are installs, so I did not run them.

```powershell
winget install --id GrafanaLabs.k6 -e          # load generator for Dev 3's PaymentsApi scenarios
winget install --id OpenJS.NodeJS.LTS -e       # Node 22 LTS; this laptop has Node 26
```

## 10. Local Postgres port

Windows Postgres services hold ports 5432 and 5433, so the dev stack's Postgres must use another port. In your
`.env`, set `POSTGRES_PORT=55432` and point `SENTINEL_DB` / `ConnectionStrings__Sentinel` at port 55432. The
alternative is to stop the Windows services, which needs an admin PowerShell:
`Stop-Service postgresql-x64-*` (and set them to Manual).

## 11. PowerShell execution policy (blocks every .ps1 script)

Windows PowerShell on this laptop refuses to run scripts ("running scripts is disabled on this system"). That is a
Windows setting, so it is yours to change. For your user only:

```powershell
Set-ExecutionPolicy -Scope CurrentUser RemoteSigned
```

Or run a single script without changing the policy: `powershell -ExecutionPolicy Bypass -File .\scripts\demo-reset.ps1`.

## 12. Demo infrastructure (PL-20)

- **Dev 3's demo tools.** `demo-reset` calls `demo/tools/k6-stop.ps1|.sh` and `demo/tools/bug-toggle.ps1|.sh off`
  when they exist, and `demo-ship-bug.ps1` needs `demo/tools/bug.patch` (applies on current main, reintroduces the
  leak in `ProcessPaymentAsync`). Agree the names with Dev 3, or tell me theirs and I will adjust.
- **Dev 2's health endpoint.** Put its URL in `.env` as `LLM_HEALTH_URL` so the readiness table checks the LLM.
- **Failover laptop.** Run `.\scripts\failover-setup.ps1` on it, copy `.env` over out of band, and register the second
  runner (label `sentinel-demo-failover`, stopped) with the lines it prints. Then test one switch end to end
  (docs/runbook.md §6): `gh variable set RUNNER_LABEL --repo reagan203/sentinal- --body sentinel-demo-failover`.
- **Prometheus admin API.** `docker-compose.dev.yml` now enables it and binds :9090 to localhost only. Recreate
  Prometheus once: `docker compose -f docker-compose.dev.yml --env-file .env up -d prometheus`.
- **PL-T43 and PL-T42.** With the full stack up: `wsl -d Ubuntu-24.04 -- bats tests/scripts/reset.bats` (three
  resets under 90 s), then `.\tests\pipeline\PL-T42.ps1` (merges three version-bump PRs; each pipeline under 4 min).
  Record the run URLs.

## 13. Before the demo (PL-19)

- The containerised API runs as `Demo` and refuses the `.env.example` secrets. If your `.env` still has them, run
  `.\scripts\new-secrets.ps1`, paste the values into `.env`, and update the `SENTINEL_TOKEN` environment secrets
  (= `SENTINEL_PIPELINE_TOKEN`). Changing `POSTGRES_PASSWORD` on an existing volume also needs
  `ALTER USER sentinel PASSWORD '...'` or a volume reset.
- If the web app is served from a tunnel, add its origin: `SENTINEL_CORS_ORIGINS=https://<tunnel>`.
- At checkpoint C3, if coverage on Application and Agents is at least 70%, set the repo variable
  `COVERAGE_ENFORCE=true` (Settings → Secrets and variables → Actions → Variables).
- After the event: rotate the tokens listed in docs/security.md.

## 14. The live checks (one command each)

Everything else is tested with recorded AI answers and a simulated GitHub. These three need your accounts. Start with
the first command: it changes nothing and lists what is missing, by name only.

```powershell
.\scripts\live-check.ps1           # what is ready and what is missing
.\scripts\live-check.ps1 model     # INC-1042 against the live model, 3 runs (uses paid tokens; -ModelRuns 10 for AI-T60)
.\scripts\live-check.ps1 github    # opens a real PR with the App, checks it, closes it and deletes its branch
.\scripts\live-check.ps1 deploy    # runs payments-cd on main; production waits for your approval in GitHub
```

| Check | Needs |
|---|---|
| `model` | `SENTINEL_LLM_PROVIDER` and that vendor's key in `.env` |
| `github` | the GitHub App of section 7 |
| `deploy` | the `SENTINEL_TOKEN` secrets of section 4, the runner of section 5, and Sentinel running at `SENTINEL_URL` |

A check with missing settings is not run and ends with an error, so a pass always means it really ran. In Bash:
`./scripts/live-check.sh` with the same words.
