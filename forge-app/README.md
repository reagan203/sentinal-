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

After installing, open any Jira issue and find the "Sentinel AI SRE" panel. Use the configure resolver to set:

- **Sentinel URL**: The base URL of your Sentinel API (e.g., `https://your-tunnel.ngrok-free.app/api/v1`)
- **Jira Project Key**: The project where incidents are created (default: `SRE`)
- **Issue Type**: The issue type for incidents (default: `Bug`)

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
