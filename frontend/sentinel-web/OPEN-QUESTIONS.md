# Open questions: Remediation screen (UI-08)

Questions the screen raised that the code could not settle on its own. Contract changes
(`contracts/openapi.yaml`) need all three developers.

| # | Question | Owner | Interim behaviour | Blocks |
|---|---|---|---|---|
| 1 | **Failing test names (UI-T23).** The SRS asks for "pass/fail counts and failing test names", but `ValidationRun.report` is a free-form object with no typed list of failures. | Dev 1 (API) + all three (contract) | The screen shows the outcome, the passed and failed counts, and the sandbox log, which contains the names as plain text. It does not read `report`. | Full UI-T23: listing the failing tests by name. The counts part passes today. |
| 2 | **Reject reason length.** The contract says `RejectRequest.reason` has `minLength: 1`; the API (`docs/components/api.md`, PL-T39) returns 400 under 10 trimmed characters. | Dev 1 + all three (contract) | The client blocks only a blank reason (UI-T25) and shows the server's 400 field error inline in the dialog, so either rule works. | Nothing. Users may see one extra round trip for a short reason. |
| 3 | **`Idempotency-Key` is not in the contract.** The API honours it on approve (repeat within 10 minutes returns the first answer). | All three (contract), then Dev 3 | Not sent. A double click is stopped in the client (ref guard plus disabled button, UI-T26), and the server's unique approval per remediation returns 409 for any duplicate. | Nothing now. It would cover a retried request after a network failure. |
| 4 | **Optional approval comment.** `ApproveRequest.comment` (up to 2000 characters) exists in the contract, and the Features guide's example approves with a comment. | Dev 3 | Approve sends `{}`, with no comment field on screen. | Nothing. Comments would only add context to the audit record. |
| 5 | **Finding a remediation from Investigation.** Remediation ids are UUIDs only, and there is no "latest remediation" endpoint. The sidebar can only point at the INC-1042 fixture's fix. | Dev 3 | The sidebar's Remediation link shows only with mock data. Against a real backend, the screen opens only from a direct link. | Reaching the screen against a real backend. The fix is a link on the Investigation screen built from the existing `GET /incidents/{id}/remediations`, with no new endpoint. |
