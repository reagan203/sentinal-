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

**Push the work.** Local `main` holds J-01..J-06, PL-01, PL-03..PL-10 and this handover. CLAUDE.md says never to
push to main yourself, so put the commits on a branch and open a PR:

```powershell
git push -u origin main:refs/heads/day1-platform
gh pr create --repo reagan203/sentinal- --base main --head day1-platform --title "Day 1: platform (J-01..J-06, PL-01, PL-03..PL-10)" --body-file docs/handover/day1-pl.md
```

If the remote `main` is still empty (no commits at all), GitHub cannot open a PR against it. In that case push
`main` once, as the repo's initial commit, before you turn on branch protection: `git push -u origin main`.

## 2. Repository settings (Step 0.7, about 10 min)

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

## 7. GitHub App (unblocks PL-11, which I skipped)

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
8. Add to `.env` (never commit it):

```text
SENTINEL_GITHUB_APP_ID=<app id from the App's General page>
SENTINEL_GITHUB_INSTALLATION_ID=<installation id>
SENTINEL_GITHUB_PRIVATE_KEY_PATH=C:\Users\reagan\.sentinel\github-app.pem
SENTINEL_GITHUB_WEBHOOK_SECRET=<the secret from step 3>
```

9. Confirm the App is **not** in any branch-protection bypass list (Settings → Branches → the `main` rule).

Then tell me, and I will do PL-11. It covers the real `IRepositoryReader`, CT-04/CT-05 against the real repo, and
PL-T22/PL-T23.

## 8. Decisions for the team

- **Verify.XunitV3** (snapshot tests, Dev 2). Version 33 needs a sponsorship or licence declaration
  (`Verify_SponsorshipLicenseIgnored`), so I left it out of `Directory.Packages.props`. Dev 2 should decide whether
  to sponsor it, pin an older version, or skip snapshots.
- **ITelemetryQuery environment parameter.** Adding `environment` to the contract is a shared change that needs
  all three of you to approve. Until then the real adapter uses `Sentinel:Prometheus:DefaultEnvironment`.
- **Shared changes I already made** (review them in the PR):
  - the PR URLs in `fixtures/inc-1042/events.json` now use `example-org/sentinel-demo`;
  - the Humanizer 3.0.10 pin in `Directory.Packages.props`.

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
