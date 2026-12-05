# 0005: Production gate = public repo + GitHub Environment reviewers

- Status: accepted
- Date: 2026-12-04
- Task: Step 0, PL-12, PL-13 (deep-end S5, S6)

## Context

FR-17 needs a human approval before production. GitHub enforces Environment required reviewers only on public
repositories for Free, Pro and Team plans; a private repo needs Enterprise. Without it the "safety gate" in the demo
silently does not exist.

## Decision

Make `reagan203/sentinal-` public (decided 4 Dec 2026). The `production` environment requires a reviewer; `staging`
and `production-rollback` do not (rollbacks are approved inside Sentinel, ADR 0010). The self-hosted runner never runs
`pull_request` jobs from forks (ADR 0008, `scripts/check-workflows.sh`).

## Consequences

- Judges can read the code; the reviewer prompt appears in the GitHub UI exactly as the SRS describes (PL-T28).
- Everything committed is public: secrets stay in `.env` and environment secrets; gitleaks and push protection run.
- The self-hosted runner must be protected (S6) because anyone can open a PR.

## Alternatives rejected

- **Enterprise trial organisation**: setup time and a trial that expires around the demo.
- **Sentinel-side gate** (production job polls a Sentinel "approved" endpoint): about 2 hours more in PL-16/PL-18 and
  weaker in the demo story, because the gate is no longer GitHub's own.
