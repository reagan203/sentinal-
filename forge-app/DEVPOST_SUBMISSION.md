# Devpost Submission — Sentinel AI SRE

## Project Name
Sentinel AI SRE

## Category
Apps for Software Teams

## Tagline
Autonomous AI Site Reliability Engineer that detects, investigates, and fixes production incidents — integrated with Jira.

## Description

### Inspiration
Production incidents cost engineering teams hours of manual investigation. SREs dig through logs, traces, and code to find root causes, then write fixes under pressure. We asked: what if AI could do 90% of that work, and engineers just approve the fix?

### What it does
Sentinel is an autonomous AI SRE that plugs into your Jira workflow:

1. **Detects** production anomalies from OpenTelemetry logs, traces, and metrics
2. **Investigates** using 5 specialized AI agents that analyze telemetry patterns, service dependencies, and source code
3. **Creates Jira issues** automatically with severity, affected service, and AI-generated summary
4. **Finds the root cause** — pinpoints the exact file and line causing the issue with confidence scores
5. **Generates a code fix**, tests it in an isolated sandbox environment
6. **Lets you approve or reject** the fix directly from the Jira issue panel
7. **Deploys** approved fixes through CI/CD with automatic verification gates and rollback capability

The Forge app provides a live panel inside every Jira issue showing the full AI investigation: findings, agent runs, token usage, remediation diffs, and PR links.

### How we built it
- **Backend**: .NET 10 modular monolith — Domain, Application, Agents, Infrastructure, Worker, and API layers
- **AI**: Gemini 3.8 Flash (default), with Anthropic Claude and OpenAI as swappable providers
- **Frontend**: React + TypeScript + Vite with TanStack Query and SignalR for realtime updates
- **Forge App**: Node.js serverless functions with Forge UI Kit (React) for the Jira issue panel
- **Database**: PostgreSQL with append-only evidence store and gap-free event sequencing
- **Telemetry**: OpenTelemetry Collector for log/trace/metric ingestion
- **Testing**: 810+ tests (unit, agent, contract, integration) with Testcontainers and xUnit v3

### Architecture
```
Production services → OpenTelemetry Collector → Sentinel Worker (detects anomalies)
                                                      ↓
                                              AI Agent Pipeline:
                                              1. Investigation Agent
                                              2. Diagnosis Agent  
                                              3. Code Analysis Agent
                                              4. Remediation Agent
                                              5. Verification Agent
                                                      ↓
                                              Sentinel API (48 endpoints)
                                                      ↕
                                              Forge App (serverless)
                                                      ↕
                                              Jira Cloud (issues + panel)
```

### Challenges
- Making AI reliably identify root causes in code (solved with multi-agent pipeline and structured JSON output)
- Ensuring sandbox isolation for AI-generated code (read-only rootfs, no network, resource limits)
- Syncing incident lifecycle across Sentinel's 25 states and 49 transitions with Jira workflows
- Google retired the gemini-2.0-flash model mid-hackathon — migrated to gemini-3.8-flash (a thinking model requiring token budget adjustments)

### What we learned
- AI agents work best with narrow, specialized roles rather than one general-purpose agent
- Structured JSON output with schema validation is essential for reliable AI pipelines
- The adapter pattern (Fake/Real) for external services made testing 10x faster
- Forge's serverless model is a natural fit for event-driven SRE workflows

### What's next
- Rovo agent integration for conversational incident investigation
- Confluence postmortem auto-generation
- Bitbucket PR integration (replacing GitHub)
- Teamwork Graph integration for automatic team routing based on code ownership

## Built With
- Atlassian Forge
- Forge UI Kit
- .NET 10
- PostgreSQL
- Gemini AI (Google)
- OpenTelemetry
- React
- TypeScript
- Docker
- GitHub Actions

## Links
- **GitHub**: https://github.com/reagan203/sentinal-
- **Demo Video**: [TODO: YouTube link]
- **Installation**: See forge-app/README.md in the repository
