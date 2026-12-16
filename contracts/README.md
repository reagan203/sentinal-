# contracts/

Shared API contracts (all three developers approve changes).

- `openapi.yaml`: OpenAPI 3.1, the 42 REST routes of SRS 10.1 plus 4 account routes (PL-22) under `http://localhost:8080/api/v1`. Every
  operation has a camelCase `operationId` (orval function names). Errors are `application/problem+json`.
  CT-14 fails CI when the running API drifts from it.
- `events.schema.json`: JSON Schema 2020-12 for the SignalR/timeline envelope (SRS 10.3) and the 18 event
  payloads (SRS 10.2). Payloads carry ids and short summaries only (deep-end R2).

Lint and validate (PowerShell):

```powershell
npx @stoplight/spectral-cli lint contracts/openapi.yaml --fail-severity=warn
npx -p ajv-cli@5 -p ajv-formats@3 ajv compile --spec=draft2020 -c ajv-formats -s contracts/events.schema.json
```
