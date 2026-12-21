import api, { route } from "@forge/api";
import { createIncident, startInvestigation, listServices } from "./sentinel-client.js";
import { syncIncidents, getIncidentIdForIssue, linkIncident, getServiceId, addJiraComment } from "./jira-sync.js";
import { doc, paragraph, text, strong } from "./adf.js";

const TRIGGER_LABELS = ["sentinel-trigger", "sre-incident"];

export async function onIssueCreatedHandler(event) {
  const issueKey = event.issue?.key;
  if (issueKey) await raiseIncidentFromIssue(issueKey);
}

export async function onIssueUpdatedHandler(event) {
  const issueKey = event.issue?.key;
  if (!issueKey) return;

  const items = event.changelog?.items || [];

  // A trigger label is usually added after the issue was created.
  if (items.some((i) => i.field === "labels")) {
    await raiseIncidentFromIssue(issueKey);
  }

  const statusChange = items.find((i) => i.field === "status");
  if (statusChange && (statusChange.toString === "Done" || statusChange.toString === "Closed")) {
    if (await getIncidentIdForIssue(issueKey)) await syncIncidents();
  }
}

// The event payload does not reliably carry labels and priority, so read them from Jira.
async function readIssue(issueKey) {
  const resp = await api
    .asApp()
    .requestJira(route`/rest/api/3/issue/${issueKey}?fields=summary,labels,priority`, {
      headers: { Accept: "application/json" },
    });
  if (!resp.ok) {
    console.error(`Failed to read Jira issue ${issueKey}: ${resp.status}`);
    return null;
  }
  return resp.json();
}

// Uses the service chosen on the admin page, or the only service Sentinel monitors.
async function resolveServiceId() {
  const configured = await getServiceId();
  if (configured) return configured;
  const services = await listServices();
  return services.length === 1 ? services[0].id : null;
}

async function raiseIncidentFromIssue(issueKey) {
  const issue = await readIssue(issueKey);
  if (!issue) return;

  const labels = issue.fields?.labels || [];
  // Issues Sentinel created itself carry "sentinel".
  if (labels.includes("sentinel")) return;
  if (!labels.some((l) => TRIGGER_LABELS.includes(l))) return;
  if (await getIncidentIdForIssue(issueKey)) return;

  const serviceId = await resolveServiceId();
  if (!serviceId) {
    await addJiraComment(
      issueKey,
      doc(
        paragraph(
          strong("Sentinel could not open an incident: "),
          text("choose the service for Jira-raised incidents on the Sentinel AI SRE admin page (Jira settings → Apps).")
        )
      )
    );
    return;
  }

  const summary = issue.fields?.summary || "Jira-triggered incident";
  const incident = await createIncident({
    serviceId,
    title: `${summary} (${issueKey})`.substring(0, 300),
    severity: mapPriorityToSeverity(issue.fields?.priority?.name),
    fingerprint: `jira:${issueKey}`,
  });

  if (!incident) {
    await addJiraComment(
      issueKey,
      doc(paragraph(strong("Sentinel could not open an incident. "), text("See the app logs for the reason.")))
    );
    return;
  }

  await linkIncident(incident.id, { jiraKey: issueKey, jiraId: issue.id, lastState: incident.state, origin: "jira" });
  const investigating = await startInvestigation(incident.id);

  await addJiraComment(
    issueKey,
    doc(
      paragraph(
        text("Sentinel opened "),
        strong(incident.key || incident.id),
        text(investigating ? " and started investigating." : ". The investigation did not start; start it from Sentinel.")
      )
    )
  );
}

// Severity is Low | Medium | High | Critical: there is no Info.
function mapPriorityToSeverity(priority) {
  const map = {
    Highest: "Critical",
    High: "High",
    Medium: "Medium",
    Low: "Low",
    Lowest: "Low",
  };
  return map[priority] || "Medium";
}
