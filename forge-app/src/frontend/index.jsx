import React, { useState, useEffect } from "react";
import ForgeReconciler, {
  Text,
  Box,
  Stack,
  Inline,
  Badge,
  Button,
  Heading,
  SectionMessage,
  Spinner,
  Tag,
  TagGroup,
  Lozenge,
  Strong,
  Link,
  Tabs,
  Tab,
  TabList,
  TabPanel,
} from "@forge/react";
import { invoke } from "@forge/bridge";

const SEVERITY_COLORS = {
  Critical: "red",
  High: "orange",
  Medium: "yellow",
  Low: "blue",
  Info: "grey",
};

const STATE_APPEARANCES = {
  New: "new",
  Investigating: "inprogress",
  DiagnosisComplete: "inprogress",
  RemediationInProgress: "inprogress",
  AwaitingApproval: "moved",
  Deploying: "inprogress",
  Verifying: "inprogress",
  Resolved: "success",
  Closed: "success",
  Escalated: "removed",
  NeedsHumanInvestigation: "removed",
};

function SentinelPanel() {
  const [data, setData] = useState(null);
  const [loading, setLoading] = useState(true);
  const [actionLoading, setActionLoading] = useState(false);
  const [tab, setTab] = useState(0);

  useEffect(() => {
    loadData();
  }, []);

  async function loadData() {
    setLoading(true);
    const result = await invoke("getIncidentForIssue");
    setData(result);
    setLoading(false);
  }

  async function handleApprove(remediationId) {
    setActionLoading(true);
    await invoke("approveRemediationAction", { remediationId });
    await loadData();
    setActionLoading(false);
  }

  async function handleReject(remediationId) {
    setActionLoading(true);
    await invoke("rejectRemediationAction", { remediationId });
    await loadData();
    setActionLoading(false);
  }

  if (loading) {
    return (
      <Box padding="space.400">
        <Stack space="space.200" alignInline="center">
          <Spinner size="large" />
          <Text>Loading Sentinel data...</Text>
        </Stack>
      </Box>
    );
  }

  if (!data || data.error) {
    return (
      <SectionMessage appearance="error">
        <Text>{data?.error || "Failed to load Sentinel data"}</Text>
      </SectionMessage>
    );
  }

  if (!data.linked) {
    return (
      <SectionMessage appearance="information">
        <Text>This issue is not linked to a Sentinel incident.</Text>
      </SectionMessage>
    );
  }

  const { incident, findings, remediations, agentRuns } = data;

  return (
    <Box padding="space.200">
      <Stack space="space.300">
        <Heading size="small">🛡️ Sentinel AI SRE</Heading>

        <Box padding="space.100" backgroundColor="color.background.neutral">
          <Stack space="space.100">
            <Inline space="space.200" alignBlock="center">
              <Strong>State:</Strong>
              <Lozenge appearance={STATE_APPEARANCES[incident.state] || "default"}>
                {incident.state}
              </Lozenge>
            </Inline>
            <Inline space="space.200" alignBlock="center">
              <Strong>Severity:</Strong>
              <Badge appearance={SEVERITY_COLORS[incident.severity] || "default"}>
                {incident.severity}
              </Badge>
            </Inline>
            {incident.serviceName && (
              <Inline space="space.200">
                <Strong>Service:</Strong>
                <Text>{incident.serviceName}</Text>
              </Inline>
            )}
            {incident.detectedAt && (
              <Inline space="space.200">
                <Strong>Detected:</Strong>
                <Text>{new Date(incident.detectedAt).toLocaleString()}</Text>
              </Inline>
            )}
          </Stack>
        </Box>

        {incident.summary && (
          <Box>
            <Strong>Summary</Strong>
            <Text>{incident.summary}</Text>
          </Box>
        )}

        <Tabs onChange={setTab} selected={tab}>
          <TabList>
            <Tab>Findings ({findings.length})</Tab>
            <Tab>Fixes ({remediations.length})</Tab>
            <Tab>AI Agents ({agentRuns.length})</Tab>
          </TabList>

          <TabPanel>
            <FindingsPanel findings={findings} />
          </TabPanel>

          <TabPanel>
            <RemediationsPanel
              remediations={remediations}
              incident={incident}
              onApprove={handleApprove}
              onReject={handleReject}
              actionLoading={actionLoading}
            />
          </TabPanel>

          <TabPanel>
            <AgentRunsPanel agentRuns={agentRuns} />
          </TabPanel>
        </Tabs>

        <Inline space="space.100">
          <Button appearance="subtle" onClick={loadData}>
            Refresh
          </Button>
        </Inline>
      </Stack>
    </Box>
  );
}

function FindingsPanel({ findings }) {
  if (findings.length === 0) {
    return <Text>No findings yet. AI investigation in progress...</Text>;
  }

  return (
    <Stack space="space.200">
      {findings.map((f, i) => (
        <Box key={i} padding="space.100" backgroundColor="color.background.neutral">
          <Stack space="space.050">
            <Inline space="space.100">
              <Tag>{f.kind || "Finding"}</Tag>
              {f.confidence && (
                <Badge>{(f.confidence * 100).toFixed(0)}%</Badge>
              )}
            </Inline>
            <Text>{f.description}</Text>
            {f.filePath && (
              <Text>
                📄 {f.filePath}
                {f.lineNumber ? `:${f.lineNumber}` : ""}
              </Text>
            )}
          </Stack>
        </Box>
      ))}
    </Stack>
  );
}

function RemediationsPanel({ remediations, incident, onApprove, onReject, actionLoading }) {
  if (remediations.length === 0) {
    return <Text>No fixes generated yet.</Text>;
  }

  return (
    <Stack space="space.200">
      {remediations.map((r, i) => (
        <Box key={i} padding="space.100" backgroundColor="color.background.neutral">
          <Stack space="space.100">
            <Inline space="space.200">
              <Strong>Status:</Strong>
              <Lozenge
                appearance={
                  r.status === "Approved"
                    ? "success"
                    : r.status === "Rejected"
                    ? "removed"
                    : "inprogress"
                }
              >
                {r.status}
              </Lozenge>
            </Inline>
            {r.description && <Text>{r.description}</Text>}
            {r.pullRequestUrl && (
              <Link href={r.pullRequestUrl} openNewTab>
                View Pull Request
              </Link>
            )}
            {r.validationPassed !== undefined && (
              <Text>
                Sandbox: {r.validationPassed ? "✅ Passed" : "❌ Failed"}
              </Text>
            )}
            {incident.state === "AwaitingApproval" && r.status === "Pending" && (
              <Inline space="space.100">
                <Button
                  appearance="primary"
                  onClick={() => onApprove(r.id)}
                  isLoading={actionLoading}
                >
                  Approve Fix
                </Button>
                <Button
                  appearance="danger"
                  onClick={() => onReject(r.id)}
                  isLoading={actionLoading}
                >
                  Reject
                </Button>
              </Inline>
            )}
          </Stack>
        </Box>
      ))}
    </Stack>
  );
}

function AgentRunsPanel({ agentRuns }) {
  if (agentRuns.length === 0) {
    return <Text>No AI agent runs recorded.</Text>;
  }

  return (
    <Stack space="space.200">
      {agentRuns.map((r, i) => (
        <Box key={i} padding="space.100" backgroundColor="color.background.neutral">
          <Stack space="space.050">
            <Inline space="space.200">
              <Strong>{r.agentName || "Agent"}</Strong>
              <Badge>{r.inputTokens + r.outputTokens} tokens</Badge>
            </Inline>
            <Text>
              Model: {r.model || "unknown"} | Duration: {r.durationMs ? `${(r.durationMs / 1000).toFixed(1)}s` : "unknown"}
            </Text>
          </Stack>
        </Box>
      ))}
    </Stack>
  );
}

ForgeReconciler.render(<SentinelPanel />);
