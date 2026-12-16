# Open questions: Remediation (UI-08) and Deployments (UI-09) screens

Questions the screen raised that the code could not settle on its own. Contract changes
(`contracts/openapi.yaml`) need all three developers.

| # | Question | Owner | Interim behaviour | Blocks |
|---|---|---|---|---|
| 1 | **Failing test names (UI-T23).** Answered (PL-24): `ValidationRun.report.failedTests` is in the contract, and the sandbox panel lists the names. | - | - | Nothing. |
| 2 | **Reject reason length.** Answered (PL-24): the contract now says `minLength: 10`, and the dialog checks it before sending. | - | - | Nothing. |
| 3 | **`Idempotency-Key`.** Answered (PL-24): it is in the contract, and Approve sends one. | - | - | Nothing. |
| 4 | **Optional approval comment.** Answered (PL-24): the decision panel has a comment field. | - | - | Nothing. |
| 5 | **Finding a remediation from Investigation.** Answered: Investigation links to the incident's fix, and the sidebar opens the latest fix and the latest incident (`LatestRemediationPage`, `LatestIncidentPage`). | - | - | Nothing. |

## Deployments (UI-09)

| # | Question | Owner | Interim behaviour | Blocks |
|---|---|---|---|---|
| 6 | **Rollback target version on GET.** Answered (PL-22): `Remediation.rollback` holds the environment, target version and image tag, so the card names them before approval. | - | - | Nothing. |
| 7 | **Rollback id equals remediation id.** Confirmed: rollbacks are remediations of kind `Rollback`, and `POST /rollbacks/{id}/approve` takes that id. | - | - | Nothing. |
| 8 | **Rollback statuses on GET.** Answered (PL-22): `Remediation.rollback.status` is Proposed, Approved, Rejected, Dispatched, Completed or Failed, and the card shows it. | - | - | Nothing. |
| 9 | **Service filter on `GET /incidents`.** Answered (PL-22): the screen asks for `serviceId` and one incident. | - | - | Nothing. |
| 10 | **The fixture has no fix deployments.** `fixtures/inc-1042/deployments.json` holds production 1.4.1 (Passed) and 1.4.2 (Pending) only. The event stream records 1.4.3 to staging and production, and `/environments` reports 1.4.3. The events lack fields that `Deployment` requires (image tag, status, times), so no rows can be built from them. | All three (shared fixture) | MSW serves the fixture as it is. With mock data, history and the recovery check show 1.4.2 Pending, and staging shows "No deployment recorded". Nothing is invented. | A mock demo of the Passed 42.8% to 0.4% recovery on this screen. Those values are in the `DeploymentVerified` event, but REST cannot reach them in mocks. |
| 11 | **Waiting-for-approval signal.** No field says "waiting for a GitHub reviewer". The screen treats a stage as waiting when `status` is not `Completed` and `conclusion` is `ActionRequired`, which is what the fixture's `production` job event does. The link is `PipelineRun.url` / `PipelineStageChanged.url`, the run page where GitHub shows Review deployments. It is linked only when it is an absolute https: URL. | Dev 1 (confirm the real webhook mapping) | As described. | Nothing, if the real `workflow_job` mapping matches the fixture. |

## History (UI-10)

`GET /incidents` supports `status` (repeatable), `severity`, `serviceId`, `q`, `page` and `pageSize` (1-100). History uses all of them, and nothing is filtered on the client to look like a server filter on a paged list.

| # | Question | Owner | Interim behaviour | Blocks |
|---|---|---|---|---|
| 12 | **Text search.** Answered (PL-22): `GET /incidents?q=` searches the key, title and service, and History has a search box. | - | - | Nothing. |
| 13 | **Multi-state filters.** Answered (PL-24): History filters by a group of statuses (`statusGroups` in `src/lib/incident-state.ts`), and each Overview tile opens the cases it counts. | - | - | Nothing. |
| 14 | **Service filter in History.** Answered (PL-24): shown once there is more than one service. | - | - | Nothing. |
| 15 | **When a report exists.** The contract gives 200 `text/markdown` or 404. The docs do not say whether an unresolved incident returns 404 or a partial report. | Dev 2 (report generator) | A 404 or an empty body shows "There is no report for INC-n yet. Sentinel writes it when the incident is resolved." and disables Download. | Nothing. |

## Realtime over SignalR (UI-17)

Names come from `src/Sentinel.Api/Hubs/IncidentHub.cs`: hub `/hubs/incidents`; `JoinIncident(Guid)`, `LeaveIncident(Guid)`, `JoinOverview()`, `LeaveOverview()`; every event sent as its type name and as `IncidentEvent`, with the envelope as the only argument. The client listens to `IncidentEvent` only.

| # | Question | Owner | Interim behaviour | Blocks |
|---|---|---|---|---|
| 16 | **Hub auth: docs and code disagree.** Answered: `docs/components/realtime.md` now describes the `[Authorize]` hub. | - | - | Nothing. |
| 17 | **Hub URL setting.** Answered: the hub URL is derived from `VITE_API_BASE_URL` (a trailing `/api/v1` becomes `/hubs/incidents`, because the hub is mapped at the server root). `VITE_HUB_URL` is now an override only, and `VITE_HUB_URL=off` keeps polling. Vite reads both at build time. | Dev 1 (only if the hub is ever served from another origin or path) | With mock data off, the SignalR client is built in and used by default. | Nothing. |
| 18 | **First connection failure.** Closed: a failed first connection is retried with the reconnect backoff (0, 2, 5, 10, 20, 30 s) while the screen shows "reconnecting". Joins made meanwhile are applied once connected, the screen then shows live, and it polls only after the last attempt fails. | - | - | Nothing. |
