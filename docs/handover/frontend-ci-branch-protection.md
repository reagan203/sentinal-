# Branch protection and `frontend-ci`

`main` requires `backend-ci / build-test` and `openapi-lint` (strict). Both `backend-ci` and `frontend-ci` run on
every pull request to `main` without a `paths:` filter, so a required check never stays "Expected". Pushes to `main`
are still filtered by path.

`frontend-ci` reports two checks, `build` and `a11y`. They are not required yet. An admin can add them under
Settings → Branches → `main` → required status checks; both have run on recent pull requests, so GitHub lists them.
