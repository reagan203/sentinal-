import { kvs } from "@forge/kvs";
import { getIncident, createIncident } from "./sentinel-client.js";
import { syncIncidents } from "./jira-sync.js";

export async function onIssueCreatedHandler(event) {
  const issue = event.issue;
  if (!issue) return;

  const labels = issue.fields?.labels || [];
  if (labels.includes("sentinel")) return;

  if (labels.includes("sentinel-trigger") || labels.includes("sre-incident")) {
    const summary = issue.fields?.summary || "Jira-triggered incident";
    const description = issue.fields?.description || "";

    const incident = await createIncident({
      summary,
      symptom: `Created from Jira issue ${issue.key}: ${description}`.substring(0, 500),
      severity: mapPriorityToSeverity(issue.fields?.priority?.name),
      source: "jira",
    });

    if (incident) {
      const syncMap = (await kvs.get("sentinel:syncMap")) || {};
      syncMap[incident.id] = {
        jiraKey: issue.key,
        jiraId: issue.id,
        lastState: incident.state,
      };
      await kvs.set("sentinel:syncMap", syncMap);
    }
  }
}

export async function onIssueUpdatedHandler(event) {
  const issue = event.issue;
  if (!issue) return;

  const labels = issue.fields?.labels || [];
  if (!labels.includes("sentinel")) return;

  const changelog = event.changelog;
  if (!changelog) return;

  const statusChange = changelog.items?.find((i) => i.field === "status");
  if (!statusChange) return;

  if (statusChange.toString === "Done" || statusChange.toString === "Closed") {
    await syncIncidents();
  }
}

function mapPriorityToSeverity(priority) {
  const map = {
    Highest: "Critical",
    High: "High",
    Medium: "Medium",
    Low: "Low",
    Lowest: "Info",
  };
  return map[priority] || "Medium";
}
