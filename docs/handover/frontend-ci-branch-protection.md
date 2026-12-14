# Branch protection + `frontend-ci` (note for the platform owner)

From: Dev 3 (UI). Re: UI-02 `frontend-ci` workflow.
Context: `docs/handover/manual-steps.md` §3 (branch protection) already records this class of issue.

## What was added

`.github/workflows/frontend-ci.yml` — workflow name `frontend-ci`, single job id `build`, so the check
context is **`frontend-ci / build`**. It runs on `ubuntu-latest` only. Triggers:

- **`pull_request` to `main`: no `paths:` filter** — so `frontend-ci / build` runs on **every** PR to `main`
  and always reports a result.
- `push` to `main`: filtered to `paths: frontend/sentinel-web/**` and the workflow file itself.
- `workflow_dispatch`.

## Status of the issue

`main` protection currently requires `backend-ci / build-test` and `openapi-lint`, `strict` (manual-steps §3).
Per that section, `frontend-ci / build` should be **added to `required_status_checks.contexts`** once this
workflow has run once on a PR, so the context name exists.

**Resolved on the frontend side:** because `frontend-ci`'s `pull_request` trigger has **no `paths:` filter**,
`frontend-ci / build` now runs on **every** PR to `main` and always reports. It is therefore safe to add as a
required `strict` check: a backend-only or docs-only PR will still run `frontend-ci` and report success, so it
will not sit "Expected" and block the merge.

**Remaining limitation — `backend-ci` (backend-owned, not changed here):** `backend-ci.yml` still uses `paths:`
filters on **both** its `pull_request` and `push` triggers (`src/**`, `tests/**`, `contracts/**`, `fixtures/**`,
props, `global.json`, `Sentinel.sln`, `.github/workflows/**`, `scripts/ci/**`). So a PR that touches **only**
`frontend/sentinel-web/**` does **not** run `backend-ci`, and the required `backend-ci / build-test` and
`openapi-lint` checks stay **"Expected"** and block the merge for non-admins (`enforce_admins` is off, so an
admin can still merge). This is exactly the caveat recorded in manual-steps §3, and it is **unchanged** by
UI-02 — it belongs to the backend workflow, which Dev 3 must not modify.

Note: `.github/workflows/**` is in `backend-ci`'s filters, so editing `frontend-ci.yml` itself *does* trigger
`backend-ci` (and its `check-workflows.sh` safety scan, which `frontend-ci` passes). The gap is only for PRs
that change frontend app code without touching any backend-filtered path.

## Options for the platform owner (for the remaining `backend-ci` gap; repo-settings/workflow changes, not UI work)

1. **Merge frontend-only PRs as admin** — simplest for the hackathon; matches current practice.
2. **Drop the `pull_request` `paths:` filter from `backend-ci`** (mirror of the UI-02 fix) so `backend-ci`
   runs on every PR and its required checks always report. This is the fix hinted at in manual-steps §3.
3. **Always-run + internal skip**: keep a required `backend-ci` job that always triggers but short-circuits
   cheaply when no backend files changed, so the context always reports success.
4. **Only require checks that run on every PR** and leave the path-filtered jobs as non-required signals.

## What I did not do (out of scope / not permitted for Dev 3)

- Did **not** change branch protection or `required_status_checks.contexts`.
- Did **not** modify `backend-ci.yml` or any other Dev 1 / Dev 3-shared workflow.
- Did **not** disable the `paths:` filters on `frontend-ci` (option 2 is the owner's call).
