# Self-hosted runner (PL-13)

The demo deploys PaymentsApi to staging (:5101) and production (:5201) on this laptop. GitHub-hosted runners
cannot reach the laptop, so `cd.yml` and `rollback.yml` run on a **self-hosted runner inside WSL2 Ubuntu**.
Every step is bash, the same as on GitHub-hosted runners, and Docker comes from Docker Desktop's WSL integration.

## Setup (once, by hand: [handover/manual-steps.md](../handover/manual-steps.md) §5)

1. `%UserProfile%\.wslconfig`: `networkingMode=mirrored` (so `localhost:5101` inside WSL is the Windows
   `localhost`) and `memory=10GB`. Then run `wsl --shutdown`.
2. Ubuntu: `/etc/wsl.conf` with `[boot] systemd=true`. Install `jq` and `curl`. `docker version` must work.
3. GitHub → Settings → Actions → Runners → New self-hosted runner → Linux x64. Run the download lines and the
   `./config.sh` line it shows, adding `--labels sentinel-demo --name sentinel-laptop --unattended`.
4. Install the runner as a service: `sudo ./svc.sh install && sudo ./svc.sh start`.

Jobs that deploy use `runs-on: [self-hosted, sentinel-demo]`.

## Operate

```bash
# inside Ubuntu, in the runner folder (e.g. ~/actions-runner)
sudo ./svc.sh status
sudo ./svc.sh stop && sudo ./svc.sh start      # restart
journalctl -u 'actions.runner.*' -f            # logs
```

```powershell
gh api repos/reagan203/sentinal-/actions/runners --jq '.runners[] | {name,status,labels:[.labels[].name]}'
```

If the runner shows **offline** after a reboot, start Ubuntu once (`wsl -d Ubuntu-24.04`). systemd then starts the
service.

## Safety rules (deep-end S6)

A self-hosted runner executes workflow code on this laptop, next to Docker and the demo databases. Code from a
fork must never reach it.

1. **Repo setting.** Settings → Actions → General → "Require approval for all external contributors".
2. **No `pull_request` job runs on `self-hosted`.** A job that targets `[self-hosted, sentinel-demo]` must be
   triggered by one of:
   - `push` to `main`;
   - `workflow_dispatch`;
   - a job protected by an environment (`staging`, `production`, `production-rollback`).

   PR checks (`backend-ci`, `frontend-ci`, PaymentsApi `ci.yml`) run on `ubuntu-latest`.
3. **If a `pull_request` job ever needs the runner,** guard it so fork PRs are skipped:
   `if: github.event.pull_request.head.repo.full_name == github.repository`.
4. **Secrets live in environments** (`SENTINEL_TOKEN` in `production` and `production-rollback`), never as plain
   repository secrets available to every job.

`scripts/check-workflows.sh` enforces rules 2–3. It runs as a step of `backend-ci`, so a workflow that puts a
`pull_request` job on the self-hosted runner without the guard fails CI. Locally:
`.\scripts\check-workflows.ps1`.
