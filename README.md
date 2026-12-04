# Sentinel

Sentinel is an autonomous AI software reliability engineer. It starts from a production symptom (error rate,
latency, connection-pool pressure), investigates telemetry, deployments and code, names the root cause with
evidence, generates and sandbox-tests a fix, opens a pull request, ships it through CI/CD with human approval on
staging and production, and ends only when live metrics prove the system recovered (or rolls back).
The source of truth is the SRS in [docs/srs](docs/srs).

## Prerequisites

| Tool | Version |
| --- | --- |
| Git | 2.4x+ |
| GitHub CLI (`gh`) | 2.x |
| .NET SDK | 10.0 (pinned in `global.json`) |
| Docker Desktop | WSL2 engine, 8 GB+ memory |
| Node.js | 22 LTS (via nvm-windows) |
| dotnet-ef | `dotnet tool restore` (repo tool manifest) |
| k6 | latest |
| Bruno or REST Client | any |

## Quickstart

_Filled in by J-06 (developer compose stack)._

## Repository map

| Path | Purpose | Owner |
| --- | --- | --- |
| `src/Sentinel.Contracts`, `src/Sentinel.Domain` | Interfaces, DTOs, entities, states | Shared (all three) |
| `fixtures/`, `contracts/` | Golden fixture INC-1042, openapi.yaml, events schema | Shared (all three) |
| `src/Sentinel.Api`, `src/Sentinel.Infrastructure`, `src/Sentinel.Worker` | API, adapters, job worker | Dev 1 Platform |
| `deploy/`, `scripts/`, `.github/workflows` (except frontend-ci) | Compose, Collector, Prometheus, CI/CD | Dev 1 Platform |
| `src/Sentinel.Application`, `src/Sentinel.Agents`, `tests/Sentinel.AgentTests` | Orchestrator and agents | Dev 2 AI |
| `frontend/sentinel-web`, `demo/`, `.github/workflows/frontend-ci.yml` | Dashboard, PaymentsApi, load tools | Dev 3 UI |
| `tests/` | Unit, integration, agent and contract tests | By project |
| `docs/` | SRS, playbook, ADRs, component docs, handover notes | All |

## Conventions (SRS A.4)

| Item | Convention |
| --- | --- |
| Branches | `pl/PL-07-otlp-ingest`, `ai/AI-05-root-cause`, `ui/UI-05-investigation` |
| Commits | `PL-07: add OTLP log ingest` (feature id first) |
| Sentinel fix branches | `sentinel/fix-INC-1042` |
| Image tags | `payments-api:1.4.3-9c41e2d` |
| Test names | `Method_Condition_Expected` plus `[Trait("Id","PL-T12")]` |
| Prompt files | `Prompts/{agent}.v{n}.md`, hash stored on each AgentRun |

Squash-merge to `main` behind green CI. Shared folders change only by a PR all three developers approve.
