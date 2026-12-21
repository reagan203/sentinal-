import Resolver from "@forge/resolver";
import { kvs } from "@forge/kvs";
import {
  getIncident,
  getIncidentFindings,
  getIncidentRemediations,
  getIncidentAgentRuns,
  getIncidentTimeline,
  getIncidentReport,
  getHealth,
  getIncidentOverview,
  approveRemediation,
  rejectRemediation,
  configureConnection,
} from "./sentinel-client.js";
import {
  syncIncidents,
  getJiraKeyForIncident,
  configureJira,
} from "./jira-sync.js";

const resolver = new Resolver();

resolver.define("getIncidentForIssue", async ({ context }) => {
  const issueKey = context.extension?.issue?.key;
  if (!issueKey) return { error: "No issue context" };

  const syncMap = (await kvs.get("sentinel:syncMap")) || {};
  const entry = Object.entries(syncMap).find(([, v]) => v.jiraKey === issueKey);
  if (!entry) return { linked: false };

  const [incidentId] = entry;
  const incident = await getIncident(incidentId);
  if (!incident) return { linked: true, error: "Incident not found in Sentinel" };

  const findings = await getIncidentFindings(incidentId);
  const remediations = await getIncidentRemediations(incidentId);
  const agentRuns = await getIncidentAgentRuns(incidentId);

  return {
    linked: true,
    incident,
    findings: findings || [],
    remediations: remediations || [],
    agentRuns: agentRuns || [],
  };
});

resolver.define("getSentinelHealth", async () => {
  return getHealth();
});

resolver.define("getSentinelOverview", async () => {
  return getIncidentOverview();
});

resolver.define("getTimeline", async ({ payload }) => {
  return getIncidentTimeline(payload.incidentId);
});

resolver.define("getReport", async ({ payload }) => {
  return getIncidentReport(payload.incidentId);
});

resolver.define("approveRemediationAction", async ({ payload }) => {
  const ok = await approveRemediation(payload.remediationId);
  return { success: ok };
});

resolver.define("rejectRemediationAction", async ({ payload }) => {
  const ok = await rejectRemediation(payload.remediationId);
  return { success: ok };
});

resolver.define("configure", async ({ payload }) => {
  const { sentinelUrl, email, password, jiraProjectKey, jiraIssueType } = payload;

  if (sentinelUrl && email && password) {
    const connected = await configureConnection(sentinelUrl, email, password);
    if (!connected) return { success: false, error: "Could not authenticate with Sentinel" };
  }

  await configureJira(jiraProjectKey, jiraIssueType);
  return { success: true };
});

resolver.define("getConfig", async () => {
  const baseUrl = (await kvs.get("sentinel:baseUrl")) || "http://localhost:8080/api/v1";
  const projectKey = (await kvs.get("sentinel:jiraProjectKey")) || "KAN";
  const issueType = (await kvs.get("sentinel:jiraIssueType")) || "Bug";
  const hasCreds = !!(await kvs.get("sentinel:credentials"));
  return { baseUrl, projectKey, issueType, hasCreds };
});

resolver.define("syncNow", async () => {
  return syncIncidents();
});

export const issuePanelHandler = resolver.getDefinitions();

export async function scheduledSyncHandler() {
  try {
    const result = await syncIncidents();
    console.log(`Scheduled sync: ${result.created} created, ${result.updated} updated out of ${result.total} incidents`);
    return result;
  } catch (err) {
    console.error("Scheduled sync failed:", err.message);
    return { error: err.message };
  }
}

export async function webhookReceiverHandler(request) {
  const body = JSON.parse(request.body);
  const eventType = body.type;

  if (eventType === "incident.created" || eventType === "incident.updated") {
    const result = await syncIncidents();
    return { statusCode: 200, body: JSON.stringify(result) };
  }

  return { statusCode: 200, body: JSON.stringify({ acknowledged: true }) };
}
