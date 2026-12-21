# Sentinel AI SRE — Atlassian Forge App

Autonomous AI Site Reliability Engineer that integrates with Jira to detect production incidents, investigate root causes using AI, generate code fixes, test them in sandboxes, and manage deployments.

## What it does

- **Auto-creates Jira issues** when Sentinel detects a production incident
- **Live investigation panel** inside Jira issues showing AI findings, code locations, and confidence scores
- **Approve/reject AI-generated fixes** directly from Jira
- **Automatic sync** every 5 minutes between Sentinel and Jira
- **Bi-directional**: create incidents from Jira by labeling issues `sentinel-trigger`

## Architecture

```
Production telemetry → Sentinel (.NET backend)
                           ↕ REST API
                      Forge App (Node.js, serverless)
                           ↕ Jira REST API
                      Jira Cloud (issues, comments, panels)
```

## Setup

### Prerequisites
- Node.js 22+
- Forge CLI (`npm i -g @forge/cli`)
- Atlassian Cloud site with Jira
- Sentinel backend running and accessible

### Install

```bash
cd forge-app
npm install
forge register        # first time only — registers the app
forge deploy          # deploys to Atlassian cloud
forge install         # installs on your Jira site
```

### Configure

After installing, a Jira administrator opens **Jira settings → Apps → Sentinel AI SRE** and sets:

- **Sentinel API URL**: the base URL of your Sentinel API (e.g., `https://your-tunnel.trycloudflare.com/api/v1`). The host must match `permissions.external.fetch.backend` in `manifest.yml`.
- **Sentinel account email and password**: an **Approver** account. The app opens incidents and records approvals with it; the password and token are kept in Forge secret storage.
- **Project key for incidents**: the Jira project where incidents are created (default: `KAN`)
- **Issue type**: the issue type for incidents (default: `Bug`)
- **Service for incidents raised from Jira**: the Sentinel service a `sentinel-trigger` issue is opened against. Automatic picks the only service when Sentinel monitors just one.

Then press **Sync now**, or wait for the 5-minute scheduled sync.

### Raise an incident from Jira

Add the label `sentinel-trigger` (or `sre-incident`) to an issue. The app opens a Sentinel incident for it, starts the investigation, links the issue, and comments with the incident key. Findings, fixes and the final report arrive as comments on that issue.

### Approve or reject a fix

When an incident reaches **AwaitingApproval** with a **Validated** fix, the issue panel shows **Approve Fix** and **Reject**. Sentinel records the decision against the app's Sentinel account, with the Jira issue and the Atlassian account id in the approval note.

### Development

```bash
forge tunnel          # runs locally with live reload
```

## How it works

1. **Detection**: Sentinel monitors production telemetry (logs, traces, metrics) and detects anomalies
2. **Investigation**: 5 AI agents analyze the incident — examining telemetry, code, and patterns
3. **Jira sync**: The Forge app creates/updates Jira issues with severity, findings, and timelines
4. **Fix generation**: AI generates a code fix, tests it in a sandboxed environment
5. **Approval**: Engineers approve or reject the fix directly from the Jira issue panel
6. **Deployment**: Approved fixes are deployed through CI/CD with verification gates

## Built with

- **Atlassian Forge** — serverless app platform
- **Forge UI Kit** — React-based UI components
- **Sentinel** — .NET 10 AI SRE backend with Gemini, Anthropic, and OpenAI support
- **PostgreSQL** — incident state and evidence storage
- **OpenTelemetry** — telemetry collection and processing
