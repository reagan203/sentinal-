import { fetch } from "@forge/api";
import { kvs } from "@forge/kvs";

const SENTINEL_URL_KEY = "sentinel:baseUrl";
const SENTINEL_TOKEN_KEY = "sentinel:authToken";
const SENTINEL_CREDS_KEY = "sentinel:credentials";

export async function getSentinelBaseUrl() {
  return (await kvs.get(SENTINEL_URL_KEY)) || "http://localhost:8080/api/v1";
}

async function getAuthToken() {
  let token = await kvs.get(SENTINEL_TOKEN_KEY);
  if (token) return token;

  const creds = await kvs.get(SENTINEL_CREDS_KEY);
  if (!creds) return null;

  const baseUrl = await getSentinelBaseUrl();
  const resp = await fetch(`${baseUrl}/auth/login`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email: creds.email, password: creds.password }),
  });

  if (!resp.ok) return null;

  const data = await resp.json();
  token = data.token;
  await kvs.set(SENTINEL_TOKEN_KEY, token);
  return token;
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

  if (resp.status === 401) {
    await kvs.delete(SENTINEL_TOKEN_KEY);
    const freshToken = await getAuthToken();
    if (freshToken) {
      headers.Authorization = `Bearer ${freshToken}`;
      return fetch(`${baseUrl}${path}`, { ...options, headers });
    }
  }

  return resp;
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

export async function getIncidentReport(id) {
  const resp = await sentinelFetch(`/incidents/${id}/report`);
  return resp.ok ? resp.json() : null;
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

export async function approveRemediation(id) {
  const resp = await sentinelFetch(`/remediations/${id}/approve`, { method: "POST" });
  return resp.ok;
}

export async function rejectRemediation(id) {
  const resp = await sentinelFetch(`/remediations/${id}/reject`, { method: "POST" });
  return resp.ok;
}

export async function createIncident(payload) {
  const resp = await sentinelFetch("/incidents", {
    method: "POST",
    body: JSON.stringify(payload),
  });
  return resp.ok ? resp.json() : null;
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
  await kvs.set(SENTINEL_URL_KEY, baseUrl);
  await kvs.set(SENTINEL_CREDS_KEY, { email, password });
  await kvs.delete(SENTINEL_TOKEN_KEY);
  const token = await getAuthToken();
  return !!token;
}
