import api, { route } from "@forge/api";
import { kvs } from "@forge/kvs";
import {
  listIncidents,
  getIncident,
  getIncidentFindings,
  getIncidentRemediations,
  getIncidentReport,
} from "./sentinel-client.js";

const SYNC_MAP_KEY = "sentinel:syncMap";
const PROJECT_KEY_SETTING = "sentinel:jiraProjectKey";
const ISSUE_TYPE_SETTING = "sentinel:jiraIssueType";

const SEVERITY_TO_PRIORITY = {
  Critical: "Highest",
  High: "High",
  Medium: "Medium",
  Low: "Low",
  Info: "Lowest",
};

const STATE_TO_STATUS_CATEGORY = {
  New: "To Do",
  Investigating: "In Progress",
  DiagnosisComplete: "In Progress",
  RemediationInProgress: "In Progress",
  AwaitingApproval: "In Progress",
  Deploying: "In Progress",
  Verifying: "In Progress",
  Resolved: "Done",
  Closed: "Done",
  Escalated: "To Do",
  NeedsHumanInvestigation: "To Do",
};

async function getSyncMap() {
  return (await kvs.get(SYNC_MAP_KEY)) || {};
}

async function saveSyncMap(map) {
  await kvs.set(SYNC_MAP_KEY, map);
}

async function getProjectKey() {
  return (await kvs.get(PROJECT_KEY_SETTING)) || "KAN";
}

async function getIssueType() {
  return (await kvs.get(ISSUE_TYPE_SETTING)) || "Bug";
}

function buildDescription(incident) {
  const lines = [
    `*Sentinel Incident ${incident.id}*`,
    "",
    `|*Field*|*Value*|`,
    `|Severity|${incident.severity || "Unknown"}|`,
    `|State|${incident.state || "Unknown"}|`,
    `|Service|${incident.serviceName || "Unknown"}|`,
    `|Detected|${incident.detectedAt || "Unknown"}|`,
    "",
    `h3. Summary`,
    incident.summary || "AI investigation in progress...",
  ];

  if (incident.symptom) {
    lines.push("", `h3. Symptom`, incident.symptom);
  }

  lines.push(
    "",
    `----`,
    `_Managed by [Sentinel AI SRE|https://github.com/reagan203/sentinal-]. Do not edit this description manually._`
  );

  return lines.join("\n");
}

function buildFindingsComment(findings) {
  if (!findings || findings.length === 0) return null;

  const lines = [
    `h3. 🔍 AI Investigation Findings`,
    "",
    `Sentinel's AI agents found ${findings.length} finding(s):`,
    "",
  ];

  for (const f of findings) {
    lines.push(
      `* *${f.kind || "Finding"}*: ${f.description || "No description"}`,
      f.filePath ? `  ** File: {{${f.filePath}}}${f.lineNumber ? `:${f.lineNumber}` : ""}` : "",
      f.confidence ? `  ** Confidence: ${(f.confidence * 100).toFixed(0)}%` : ""
    );
  }

  return lines.filter(Boolean).join("\n");
}

function buildRemediationComment(remediation) {
  if (!remediation) return null;

  const lines = [
    `h3. 🔧 AI-Generated Fix`,
    "",
    `|*Field*|*Value*|`,
    `|Status|${remediation.status || "Unknown"}|`,
    remediation.pullRequestUrl
      ? `|Pull Request|[View PR|${remediation.pullRequestUrl}]|`
      : null,
    remediation.description
      ? `|Description|${remediation.description}|`
      : null,
    "",
    remediation.validationPassed !== undefined
      ? `Sandbox validation: ${remediation.validationPassed ? "✅ Passed" : "❌ Failed"}`
      : "",
  ];

  return lines.filter(Boolean).join("\n");
}

export async function createJiraIssue(incident) {
  const projectKey = await getProjectKey();
  const issueType = await getIssueType();

  const title = `[Sentinel] ${incident.severity || "P?"}: ${
    incident.summary || `Incident ${incident.id}`
  }`;

  const body = {
    fields: {
      project: { key: projectKey },
      summary: title.substring(0, 255),
      description: buildDescription(incident),
      issuetype: { name: issueType },
      labels: ["sentinel", "ai-sre", `severity-${(incident.severity || "unknown").toLowerCase()}`],
    },
  };

  const priority = SEVERITY_TO_PRIORITY[incident.severity];
  if (priority) {
    body.fields.priority = { name: priority };
  }

  const resp = await api
    .asApp()
    .requestJira(route`/rest/api/3/issue`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });

  if (!resp.ok) {
    console.error(`Failed to create Jira issue: ${resp.status} ${await resp.text()}`);
    return null;
  }

  const issue = await resp.json();

  const syncMap = await getSyncMap();
  syncMap[incident.id] = { jiraKey: issue.key, jiraId: issue.id, lastState: incident.state };
  await saveSyncMap(syncMap);

  return issue;
}

export async function updateJiraIssue(jiraKey, incident) {
  const body = {
    fields: {
      summary: `[Sentinel] ${incident.severity || "P?"}: ${
        incident.summary || `Incident ${incident.id}`
      }`.substring(0, 255),
      description: buildDescription(incident),
    },
  };

  const resp = await api
    .asApp()
    .requestJira(route`/rest/api/3/issue/${jiraKey}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });

  if (!resp.ok) {
    console.error(`Failed to update Jira issue ${jiraKey}: ${resp.status}`);
  }
}

export async function addJiraComment(jiraKey, body) {
  if (!body) return;

  const resp = await api
    .asApp()
    .requestJira(route`/rest/api/3/issue/${jiraKey}/comment`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        body: body,
      }),
    });

  if (!resp.ok) {
    console.error(`Failed to add comment to ${jiraKey}: ${resp.status}`);
  }
}

export async function syncIncidents() {
  const syncMap = await getSyncMap();
  const { items: incidents } = await listIncidents(1, 50);

  let created = 0;
  let updated = 0;

  for (const incident of incidents || []) {
    const existing = syncMap[incident.id];

    if (!existing) {
      const issue = await createJiraIssue(incident);
      if (issue) {
        created++;
        const findings = await getIncidentFindings(incident.id);
        const findingsComment = buildFindingsComment(findings);
        if (findingsComment) await addJiraComment(issue.key, findingsComment);
      }
    } else if (existing.lastState !== incident.state) {
      const full = await getIncident(incident.id);
      if (full) {
        await updateJiraIssue(existing.jiraKey, full);
        existing.lastState = full.state;

        if (
          full.state === "AwaitingApproval" ||
          full.state === "DiagnosisComplete"
        ) {
          const findings = await getIncidentFindings(incident.id);
          const findingsComment = buildFindingsComment(findings);
          if (findingsComment) await addJiraComment(existing.jiraKey, findingsComment);
        }

        if (full.state === "AwaitingApproval") {
          const remediations = await getIncidentRemediations(incident.id);
          for (const r of remediations || []) {
            const remComment = buildRemediationComment(r);
            if (remComment) await addJiraComment(existing.jiraKey, remComment);
          }
        }

        if (full.state === "Resolved" || full.state === "Closed") {
          const report = await getIncidentReport(incident.id);
          if (report && report.markdown) {
            await addJiraComment(
              existing.jiraKey,
              `h3. 📋 Incident Report\n\n${report.markdown}`
            );
          }
        }
      }
      updated++;
    }
  }

  await saveSyncMap(syncMap);
  return { created, updated, total: (incidents || []).length };
}

export async function getJiraKeyForIncident(incidentId) {
  const syncMap = await getSyncMap();
  return syncMap[incidentId]?.jiraKey || null;
}

export async function configureJira(projectKey, issueType) {
  if (projectKey) await kvs.set(PROJECT_KEY_SETTING, projectKey);
  if (issueType) await kvs.set(ISSUE_TYPE_SETTING, issueType);
}
