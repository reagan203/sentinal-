import Resolver from "@forge/resolver";
import {
  getIncident,
  getIncidentFindings,
  getIncidentRemediations,
  getIncidentAgentRuns,
  getIncidentTimeline,
  getIncidentReport,
  getRemediation,
  getHealth,
  getIncidentOverview,
  approveRemediation,
  rejectRemediation,
  configureConnection,
  getSentinelBaseUrl,
  hasCredentials,
  listServices,
} from "./sentinel-client.js";
import {
  syncIncidents,
  configureJira,
  getIncidentIdForIssue,
  getProjectKey,
  getIssueType,
  getServiceId,
} from "./jira-sync.js";

// ---- Issue panel: every Jira user who can see the issue can call these. ----

const panel = new Resolver();

panel.define("getIncidentForIssue", async ({ context }) => {
  const issueKey = context.extension?.issue?.key;
  if (!issueKey) return { error: "No issue context" };

  const incidentId = await getIncidentIdForIssue(issueKey);
  if (!incidentId) return { linked: false };

  const incident = await getIncident(incidentId);
  if (!incident) return { linked: true, error: "Incident not found in Sentinel" };

  const [findings, remediations, agentRuns] = await Promise.all([
    getIncidentFindings(incidentId),
    getIncidentRemediations(incidentId),
    getIncidentAgentRuns(incidentId),
  ]);

  return {
    linked: true,
    incident,
    findings: findings || [],
    remediations: remediations || [],
    agentRuns: agentRuns || [],
  };
});

panel.define("getSentinelHealth", async () => getHealth());

panel.define("getSentinelOverview", async () => getIncidentOverview());

panel.define("getTimeline", async ({ payload, context }) => {
  const incidentId = await getIncidentIdForIssue(context.extension?.issue?.key);
  return incidentId && incidentId === payload.incidentId ? getIncidentTimeline(incidentId) : [];
});

panel.define("getReport", async ({ payload, context }) => {
  const incidentId = await getIncidentIdForIssue(context.extension?.issue?.key);
  return incidentId && incidentId === payload.incidentId ? getIncidentReport(incidentId) : null;
});

// Only a remediation of the incident linked to this issue can be decided from it.
async function remediationOfThisIssue(context, remediationId) {
  const issueKey = context.extension?.issue?.key;
  const incidentId = await getIncidentIdForIssue(issueKey);
  if (!incidentId) return { error: "This issue is not linked to a Sentinel incident." };
  const remediation = await getRemediation(remediationId);
  if (!remediation || remediation.incidentId !== incidentId) {
    return { error: "That fix does not belong to this issue's incident." };
  }
  return { issueKey, remediation };
}

// Sentinel records the decision against the app's Sentinel account; the Jira user goes in the note.
function decidedBy(context, issueKey) {
  return `from Jira issue ${issueKey} by Atlassian account ${context.accountId || "unknown"}`;
}

panel.define("approveRemediationAction", async ({ payload, context }) => {
  const check = await remediationOfThisIssue(context, payload.remediationId);
  if (check.error) return { success: false, error: check.error };
  return approveRemediation(check.remediation.id, `Approved ${decidedBy(context, check.issueKey)}`);
});

panel.define("rejectRemediationAction", async ({ payload, context }) => {
  const check = await remediationOfThisIssue(context, payload.remediationId);
  if (check.error) return { success: false, error: check.error };
  const reason = (payload.reason || "").trim();
  const note = `Rejected ${decidedBy(context, check.issueKey)}`;
  return rejectRemediation(check.remediation.id, reason ? `${reason} (${note})` : note);
});

export const issuePanelHandler = panel.getDefinitions();

// ---- Admin page: only Jira administrators can open it. ----

const admin = new Resolver();

admin.define("getConfig", async () => ({
  baseUrl: await getSentinelBaseUrl(),
  projectKey: await getProjectKey(),
  issueType: await getIssueType(),
  serviceId: await getServiceId(),
  hasCreds: await hasCredentials(),
}));

admin.define("configure", async ({ payload }) => {
  const { sentinelUrl, email, password, jiraProjectKey, jiraIssueType, serviceId } = payload;

  if (sentinelUrl && email && password) {
    const connected = await configureConnection(sentinelUrl, email, password);
    if (!connected) return { success: false, error: "Could not sign in to Sentinel with that URL, email and password." };
  }

  await configureJira(jiraProjectKey, jiraIssueType, serviceId);
  return { success: true };
});

admin.define("listServices", async () => listServices());

admin.define("getSentinelHealth", async () => getHealth());

admin.define("syncNow", async () => syncIncidents());

export const adminPageHandler = admin.getDefinitions();

// ---- Scheduled sync and web trigger ----

export async function scheduledSyncHandler() {
  try {
    const result = await syncIncidents();
    console.log(
      `Scheduled sync: ${result.created} created, ${result.updated} updated, ${result.failed} failed out of ${result.total} incidents`
    );
    return result;
  } catch (err) {
    console.error("Scheduled sync failed:", err.message);
    return { error: err.message };
  }
}

export async function webhookReceiverHandler(request) {
  let body;
  try {
    body = JSON.parse(request.body || "{}");
  } catch {
    return { statusCode: 400, body: JSON.stringify({ error: "Body must be JSON" }) };
  }

  const eventType = body.type;
  if (eventType === "incident.created" || eventType === "incident.updated") {
    const result = await syncIncidents();
    return { statusCode: 200, body: JSON.stringify(result) };
  }

  return { statusCode: 200, body: JSON.stringify({ acknowledged: true }) };
}
