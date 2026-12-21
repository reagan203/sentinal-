import api, { route } from "@forge/api";
import { kvs } from "@forge/kvs";
import {
  listIncidents,
  getIncidentFindings,
  getIncidentRemediations,
  getIncidentReport,
} from "./sentinel-client.js";
import { doc, paragraph, heading, bulletList, text, strong, code, link, rule, markdownToAdf } from "./adf.js";

const SYNC_MAP_KEY = "sentinel:syncMap";
const PROJECT_KEY_SETTING = "sentinel:jiraProjectKey";
const ISSUE_TYPE_SETTING = "sentinel:jiraIssueType";
const SERVICE_ID_SETTING = "sentinel:serviceId";

export const DEFAULT_PROJECT_KEY = "KAN";
export const DEFAULT_ISSUE_TYPE = "Bug";

// Severity is Low | Medium | High | Critical (contracts/openapi.yaml Severity).
const SEVERITY_TO_PRIORITY = {
  Critical: "Highest",
  High: "High",
  Medium: "Medium",
  Low: "Low",
};

// Findings are worth posting once diagnosis is over: any state except these.
const BEFORE_DIAGNOSIS = new Set(["Detected", "Investigating", "Diagnosing"]);

// From AwaitingApproval on, the proposed fixes are known.
const FIXES_PROPOSED = new Set([
  "AwaitingApproval",
  "Approved",
  "PullRequestOpened",
  "CIRunning",
  "DeployingStaging",
  "VerifyingStaging",
  "AwaitingProductionApproval",
  "DeployingProduction",
  "VerifyingRecovery",
  "Resolved",
  "Closed",
  "Rejected",
  "CIFailed",
  "StagingRegression",
  "RollingBack",
]);

const FINISHED = new Set(["Resolved", "Closed"]);

export async function getSyncMap() {
  return (await kvs.get(SYNC_MAP_KEY)) || {};
}

export async function saveSyncMap(map) {
  await kvs.set(SYNC_MAP_KEY, map);
}

export async function getProjectKey() {
  return (await kvs.get(PROJECT_KEY_SETTING)) || DEFAULT_PROJECT_KEY;
}

export async function getIssueType() {
  return (await kvs.get(ISSUE_TYPE_SETTING)) || DEFAULT_ISSUE_TYPE;
}

export async function getServiceId() {
  return (await kvs.get(SERVICE_ID_SETTING)) || null;
}

function issueTitle(incident) {
  return `[Sentinel] ${incident.severity || "Unknown"}: ${incident.key ? `${incident.key} ` : ""}${
    incident.title || `Incident ${incident.id}`
  }`.substring(0, 255);
}

function buildDescription(incident) {
  return doc(
    paragraph(strong(`Sentinel incident ${incident.key || incident.id}`)),
    bulletList([
      [strong("Severity: "), text(incident.severity || "Unknown")],
      [strong("State: "), text(incident.state || "Unknown")],
      [strong("Service: "), text(incident.serviceName || "Unknown")],
      [strong("Started: "), text(incident.startedAt || "Unknown")],
      incident.resolvedAt ? [strong("Resolved: "), text(incident.resolvedAt)] : null,
    ]),
    heading(3, "Summary"),
    paragraph(text(incident.title || "AI investigation in progress...")),
    rule(),
    paragraph(
      text("Managed by "),
      link("Sentinel AI SRE", "https://github.com/reagan203/sentinal-"),
      text(". Do not edit this description manually.")
    )
  );
}

// Finding: { kind, description, confidence (0..1), disproof }.
function buildFindingsComment(findings) {
  if (!findings || findings.length === 0) return null;

  return doc(
    heading(3, "🔍 AI Investigation Findings"),
    paragraph(text(`Sentinel's AI agents found ${findings.length} finding(s):`)),
    bulletList(
      findings.map((f) => [
        strong(`${f.kind || "Finding"}: `),
        text(f.description || "No description"),
        f.confidence != null ? text(` (confidence ${(f.confidence * 100).toFixed(0)}%)`) : null,
      ])
    )
  );
}

// Remediation: { kind, status, explanation, risks, branchName, filesChanged, linesChanged }.
function buildRemediationComment(remediation) {
  if (!remediation) return null;

  return doc(
    heading(3, "🔧 AI-Generated Fix"),
    bulletList([
      [strong("Status: "), text(remediation.status || "Unknown")],
      [strong("Kind: "), text(remediation.kind || "Unknown")],
      remediation.branchName ? [strong("Branch: "), code(remediation.branchName)] : null,
      remediation.filesChanged?.length
        ? [strong("Files: "), text(`${remediation.filesChanged.join(", ")} (${remediation.linesChanged} lines)`)]
        : null,
    ]),
    remediation.explanation ? paragraph(text(remediation.explanation)) : null,
    remediation.risks ? paragraph(strong("Risks: "), text(remediation.risks)) : null,
    paragraph(
      text(
        remediation.status === "Validated"
          ? "Sandbox validation: ✅ Passed. Approve or reject it in the Sentinel AI SRE panel on this issue."
          : remediation.status === "ValidationFailed"
          ? "Sandbox validation: ❌ Failed"
          : `Sandbox validation: ${remediation.status}`
      )
    )
  );
}

function buildReportComment(markdown) {
  const report = markdownToAdf(markdown);
  return doc(heading(3, "📋 Incident Report"), report.content);
}

async function requestJiraIssue(body) {
  return api.asApp().requestJira(route`/rest/api/3/issue`, {
    method: "POST",
    headers: { "Content-Type": "application/json", Accept: "application/json" },
    body: JSON.stringify(body),
  });
}

export async function createJiraIssue(incident) {
  const projectKey = await getProjectKey();
  const issueType = await getIssueType();

  const body = {
    fields: {
      project: { key: projectKey },
      summary: issueTitle(incident),
      description: buildDescription(incident),
      issuetype: { name: issueType },
      labels: ["sentinel", "ai-sre", `severity-${(incident.severity || "unknown").toLowerCase()}`],
    },
  };

  const priority = SEVERITY_TO_PRIORITY[incident.severity];
  if (priority) body.fields.priority = { name: priority };

  let resp = await requestJiraIssue(body);

  // Some projects have no Priority field on the create screen: try again without it.
  if (resp.status === 400 && body.fields.priority) {
    const error = await resp.text();
    if (error.includes("priority")) {
      delete body.fields.priority;
      resp = await requestJiraIssue(body);
    } else {
      console.error(`Failed to create Jira issue: 400 ${error}`);
      return null;
    }
  }

  if (!resp.ok) {
    console.error(`Failed to create Jira issue: ${resp.status} ${await resp.text()}`);
    return null;
  }

  return resp.json();
}

export async function updateJiraIssue(jiraKey, incident) {
  const body = {
    fields: {
      summary: issueTitle(incident),
      description: buildDescription(incident),
    },
  };

  const resp = await api.asApp().requestJira(route`/rest/api/3/issue/${jiraKey}`, {
    method: "PUT",
    headers: { "Content-Type": "application/json", Accept: "application/json" },
    body: JSON.stringify(body),
  });

  if (!resp.ok) {
    console.error(`Failed to update Jira issue ${jiraKey}: ${resp.status} ${await resp.text()}`);
  }
  return resp.ok;
}

// body is an ADF document.
export async function addJiraComment(jiraKey, body) {
  if (!body) return false;

  const resp = await api.asApp().requestJira(route`/rest/api/3/issue/${jiraKey}/comment`, {
    method: "POST",
    headers: { "Content-Type": "application/json", Accept: "application/json" },
    body: JSON.stringify({ body }),
  });

  if (!resp.ok) {
    console.error(`Failed to add comment to ${jiraKey}: ${resp.status} ${await resp.text()}`);
  }
  return resp.ok;
}

// Posts findings, fixes and the report once each, as the incident moves on. Mutates link.posted.
async function postProgressComments(incident, link) {
  const posted = (link.posted ||= {});
  posted.remediations ||= [];

  if (!posted.findings && !BEFORE_DIAGNOSIS.has(incident.state)) {
    const comment = buildFindingsComment(await getIncidentFindings(incident.id));
    if (comment && (await addJiraComment(link.jiraKey, comment))) posted.findings = true;
  }

  if (FIXES_PROPOSED.has(incident.state)) {
    for (const r of (await getIncidentRemediations(incident.id)) || []) {
      if (posted.remediations.includes(r.id)) continue;
      if (await addJiraComment(link.jiraKey, buildRemediationComment(r))) posted.remediations.push(r.id);
    }
  }

  if (!posted.report && FINISHED.has(incident.state)) {
    const markdown = await getIncidentReport(incident.id);
    if (markdown && (await addJiraComment(link.jiraKey, buildReportComment(markdown)))) posted.report = true;
  }
}

export async function syncIncidents() {
  const syncMap = await getSyncMap();
  const { items: incidents } = await listIncidents(1, 50);

  let created = 0;
  let updated = 0;
  let failed = 0;

  for (const incident of incidents || []) {
    try {
      let link = syncMap[incident.id];

      if (!link) {
        const issue = await createJiraIssue(incident);
        if (!issue) {
          failed++;
          continue;
        }
        link = { jiraKey: issue.key, jiraId: issue.id, lastState: incident.state, posted: {} };
        syncMap[incident.id] = link;
        // Save at once: an error later in this run must not lose the link and create the issue again.
        await saveSyncMap(syncMap);
        created++;
        await postProgressComments(incident, link);
      } else if (link.lastState !== incident.state) {
        // An issue someone raised in Jira keeps their own summary and description: it only gets comments.
        if (link.origin !== "jira") await updateJiraIssue(link.jiraKey, incident);
        link.lastState = incident.state;
        updated++;
        await postProgressComments(incident, link);
      }
    } catch (err) {
      failed++;
      console.error(`Sync failed for incident ${incident.id}: ${err.message}`);
    }
  }

  await saveSyncMap(syncMap);
  return { created, updated, failed, total: (incidents || []).length };
}

export async function getJiraKeyForIncident(incidentId) {
  const syncMap = await getSyncMap();
  return syncMap[incidentId]?.jiraKey || null;
}

export async function getIncidentIdForIssue(issueKey) {
  const syncMap = await getSyncMap();
  const entry = Object.entries(syncMap).find(([, v]) => v.jiraKey === issueKey);
  return entry ? entry[0] : null;
}

export async function linkIncident(incidentId, link) {
  const syncMap = await getSyncMap();
  syncMap[incidentId] = { posted: {}, ...link };
  await saveSyncMap(syncMap);
}

export async function configureJira(projectKey, issueType, serviceId) {
  if (projectKey) await kvs.set(PROJECT_KEY_SETTING, projectKey);
  if (issueType) await kvs.set(ISSUE_TYPE_SETTING, issueType);
  if (serviceId !== undefined) {
    if (serviceId) await kvs.set(SERVICE_ID_SETTING, serviceId);
    else await kvs.delete(SERVICE_ID_SETTING);
  }
}
