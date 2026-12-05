# 0008: Self-hosted runner in WSL2, never for pull_request jobs

- Status: accepted
- Date: 2026-12-04
- Task: PL-13 (deep-end S6, S7)

## Context

The cd pipeline deploys to Docker stacks on the demo laptop, which GitHub-hosted runners cannot reach. The repo is
public (ADR 0005), so a fork PR could try to run code on any self-hosted runner it can target.

## Decision

One Linux runner inside WSL2 Ubuntu (label `sentinel-demo`), using Docker Desktop's engine through WSL integration and
mirrored networking. Only `payments-cd` (push to main) and `payments-rollback` (workflow_dispatch) run on it;
`payments-ci` for pull requests runs on `ubuntu-latest`. `scripts/check-workflows.sh` fails CI if a pull_request
workflow has an unguarded self-hosted job. Fork PR workflows need approval (repo setting). A failover laptop has a
second runner, `sentinel-demo-failover`, selected through `vars.RUNNER_LABEL` (PL-20).

## Consequences

- Deploy steps are bash, like hosted runners; local buildx and NuGet caches keep the pipeline under 4 minutes.
- The laptop must stay awake and online during the demo.

## Alternatives rejected

- **Windows runner**: PowerShell-only steps and weaker Docker integration.
- **GitHub-hosted runners + a tunnel to the laptop's Docker**: exposes the Docker API.
