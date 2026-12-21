import { fetch } from "@forge/api";
import { kvs } from "@forge/kvs";

const SENTINEL_URL_KEY = "sentinel:baseUrl";
const SENTINEL_TOKEN_KEY = "sentinel:authToken";
const SENTINEL_CREDS_KEY = "sentinel:credentials";
const DEFAULT_BASE_URL = "http://localhost:8080/api/v1";

export async function getSentinelBaseUrl() {
  return (await kvs.get(SENTINEL_URL_KEY)) || DEFAULT_BASE_URL;
}

export async function hasCredentials() {
  return !!(await kvs.getSecret(SENTINEL_CREDS_KEY));
}

// POST /auth/login answers { accessToken, expiresAt, user } (contracts/openapi.yaml LoginResponse).
async function login() {
  const creds = await kvs.getSecret(SENTINEL_CREDS_KEY);
  if (!creds) return null;

  const baseUrl = await getSentinelBaseUrl();
  const resp = await fetch(`${baseUrl}/auth/login`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email: creds.email, password: creds.password }),
  });

  if (!resp.ok) {
    console.error(`Sentinel login failed: ${resp.status}`);
    return null;
  }

  const data = await resp.json();
  if (!data.accessToken) return null;
  await kvs.setSecret(SENTINEL_TOKEN_KEY, data.accessToken);
  return data.accessToken;
}

async function getAuthToken() {
  return (await kvs.getSecret(SENTINEL_TOKEN_KEY)) || login();
}

async function sentinelFetch(path, options = {}) {
  const baseUrl = await getSentinelBaseUrl();
  const token = await getAuthToken();

  const headers = {
    "Content-Type": "application/json",
    ...(token ? { Authorization: `Bearer ${token}` } : {}),
    ...options.headers,
  };

  const resp = await fetch(`${baseUrl}${path}`, { ...options, headers });

  // The token expired: sign in again once.
  if (resp.status === 401 && token) {
    await kvs.deleteSecret(SENTINEL_TOKEN_KEY);
    const freshToken = await login();
    if (freshToken) {
      headers.Authorization = `Bearer ${freshToken}`;
      return fetch(`${baseUrl}${path}`, { ...options, headers });
    }
  }

  return resp;
}

// Errors are application/problem+json; return the most useful line of one.
async function problemMessage(resp) {
  try {
    const problem = await resp.json();
    return problem.detail || problem.title || `Sentinel answered ${resp.status}`;
  } catch {
    return `Sentinel answered ${resp.status}`;
  }
}

async function decision(resp) {
  if (resp.ok) return { success: true };
  return { success: false, status: resp.status, error: await problemMessage(resp) };
}

export async function listIncidents(page = 1, pageSize = 20) {
  const resp = await sentinelFetch(`/incidents?page=${page}&pageSize=${pageSize}`);
  return resp.ok ? resp.json() : { items: [], total: 0 };
}

export async function getIncident(id) {
  const resp = await sentinelFetch(`/incidents/${id}`);
  return resp.ok ? resp.json() : null;
}

export async function getIncidentTimeline(id) {
  const resp = await sentinelFetch(`/incidents/${id}/timeline`);
  return resp.ok ? resp.json() : [];
}

export async function getIncidentFindings(id) {
  const resp = await sentinelFetch(`/incidents/${id}/findings`);
  return resp.ok ? resp.json() : [];
}

export async function getIncidentRemediations(id) {
  const resp = await sentinelFetch(`/incidents/${id}/remediations`);
  return resp.ok ? resp.json() : [];
}

// The report is text/markdown, not JSON.
export async function getIncidentReport(id) {
  const resp = await sentinelFetch(`/incidents/${id}/report`, { headers: { Accept: "text/markdown" } });
  return resp.ok ? resp.text() : null;
}

export async function getIncidentAgentRuns(id) {
  const resp = await sentinelFetch(`/incidents/${id}/agents`);
  return resp.ok ? resp.json() : [];
}

export async function getIncidentEvidence(id) {
  const resp = await sentinelFetch(`/incidents/${id}/evidence`);
  return resp.ok ? resp.json() : [];
}

export async function getRemediation(id) {
  const resp = await sentinelFetch(`/remediations/${id}`);
  return resp.ok ? resp.json() : null;
}

export async function getRemediationDiff(id) {
  const resp = await sentinelFetch(`/remediations/${id}/diff`);
  return resp.ok ? resp.json() : null;
}

// Approver role and a Validated remediation are required; the comment goes on the approval record.
export async function approveRemediation(id, comment) {
  const resp = await sentinelFetch(`/remediations/${id}/approve`, {
    method: "POST",
    body: JSON.stringify({ comment: comment || null }),
  });
  return decision(resp);
}

// RejectRequest.reason is required: at least 10 characters.
export async function rejectRemediation(id, reason) {
  const resp = await sentinelFetch(`/remediations/${id}/reject`, {
    method: "POST",
    body: JSON.stringify({ reason }),
  });
  return decision(resp);
}

// CreateIncidentRequest: { serviceId, title, severity, fingerprint? }. Approver role.
export async function createIncident(payload) {
  const resp = await sentinelFetch("/incidents", {
    method: "POST",
    body: JSON.stringify(payload),
  });
  if (resp.ok) return resp.json();
  console.error(`Sentinel create incident failed: ${resp.status} ${await problemMessage(resp)}`);
  return null;
}

// A manual incident stays Detected until its investigation is started.
export async function startInvestigation(id) {
  const resp = await sentinelFetch(`/incidents/${id}/investigate`, { method: "POST" });
  if (!resp.ok) console.error(`Sentinel investigate failed for ${id}: ${resp.status}`);
  return resp.ok;
}

// Every monitored service, for choosing where Jira-raised incidents go.
export async function listServices() {
  const resp = await sentinelFetch("/projects?page=1&pageSize=100");
  if (!resp.ok) return [];
  const { items = [] } = await resp.json();
  const projects = await Promise.all(
    items.map(async (p) => {
      const r = await sentinelFetch(`/projects/${p.id}`);
      return r.ok ? r.json() : null;
    })
  );
  return projects
    .filter(Boolean)
    .flatMap((p) => (p.services || []).map((s) => ({ id: s.id, name: s.name, project: p.name })));
}

export async function getHealth() {
  const baseUrl = await getSentinelBaseUrl();
  try {
    const resp = await fetch(`${baseUrl}/health`);
    return resp.ok ? resp.json() : { status: "unreachable" };
  } catch {
    return { status: "unreachable" };
  }
}

export async function getIncidentOverview() {
  const resp = await sentinelFetch("/incidents/overview");
  return resp.ok ? resp.json() : null;
}

export async function configureConnection(baseUrl, email, password) {
  await kvs.set(SENTINEL_URL_KEY, baseUrl.replace(/\/+$/, ""));
  await kvs.setSecret(SENTINEL_CREDS_KEY, { email, password });
  await kvs.deleteSecret(SENTINEL_TOKEN_KEY);
  const token = await login();
  return !!token;
}
