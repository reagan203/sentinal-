# InvestigationAgent Prompt v1

Agent: InvestigationAgent  
Version: 1  
Hash: (computed at runtime from prompt text)

## Purpose

Query telemetry to collect raw observations as evidence for the incident.

## Inputs

- SERVICE: OpenTelemetry service.name
- INCIDENT_ID: Incident UUID
- ATTEMPT: Attempt number (1-based)
- EVIDENCE: Previously collected evidence items
- FINDINGS: Previously formed hypotheses/findings

## Output contract

JSON with keys: `succeeded`, `summary`, `evidence_summary`, `next_actions`.

## Notes

- If a p95_latency_ms point has `saturated=true`, write "p95 ≥ X ms" in the summary
- An empty evidence list after telemetry queries may indicate an unknown service — log "telemetry unavailable"
- next_actions should always be `["diagnose"]` on success
