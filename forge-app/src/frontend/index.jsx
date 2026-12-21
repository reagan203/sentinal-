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
  Lozenge,
  Strong,
  Textfield,
  Tabs,
  Tab,
  TabList,
  TabPanel,
} from "@forge/react";
import { invoke } from "@forge/bridge";

// Badge appearances: see @atlaskit/badge.
const SEVERITY_APPEARANCES = {
  Critical: "danger",
  High: "warning",
  Medium: "information",
  Low: "neutral",
};

// contracts/openapi.yaml IncidentState.
const STATE_APPEARANCES = {
  Detected: "new",
  Investigating: "inprogress",
  Diagnosing: "inprogress",
  AnalyzingCode: "inprogress",
  Remediating: "inprogress",
  Validating: "inprogress",
  AwaitingApproval: "moved",
  Approved: "inprogress",
  PullRequestOpened: "inprogress",
  CIRunning: "inprogress",
  DeployingStaging: "inprogress",
  VerifyingStaging: "inprogress",
  AwaitingProductionApproval: "moved",
  DeployingProduction: "inprogress",
  VerifyingRecovery: "inprogress",
  Resolved: "success",
  Closed: "success",
  NeedsHumanInvestigation: "removed",
  Escalated: "removed",
  ValidationFailed: "removed",
  Rejected: "removed",
  CIFailed: "removed",
  StagingRegression: "removed",
  RollingBack: "moved",
};

// contracts/openapi.yaml Remediation.status.
const REMEDIATION_APPEARANCES = {
  Proposed: "new",
  Validating: "inprogress",
  Validated: "moved",
  ValidationFailed: "removed",
  Approved: "success",
  Rejected: "removed",
  PullRequestOpened: "success",
  Superseded: "default",
};

function SentinelPanel() {
  const [data, setData] = useState(null);
  const [loading, setLoading] = useState(true);
  const [actionLoading, setActionLoading] = useState(false);
  const [actionError, setActionError] = useState(null);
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

  async function decide(action, payload) {
    setActionLoading(true);
    setActionError(null);
    const result = await invoke(action, payload);
    if (!result?.success) setActionError(result?.error || "Sentinel did not accept the decision.");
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
        <Text>This issue is not linked to a Sentinel incident. Add the label sentinel-trigger to open one.</Text>
      </SectionMessage>
    );
  }

  const { incident, findings, remediations, agentRuns } = data;

  return (
    <Box padding="space.200">
      <Stack space="space.300">
        <Heading size="small">🛡️ Sentinel AI SRE · {incident.key}</Heading>

        {actionError && (
          <SectionMessage appearance="error">
            <Text>{actionError}</Text>
          </SectionMessage>
        )}

        <Box padding="space.100" backgroundColor="color.background.neutral">
          <Stack space="space.100">
            <Inline space="space.200" alignBlock="center">
              <Strong>State:</Strong>
              <Lozenge appearance={STATE_APPEARANCES[incident.state] || "default"}>{incident.state}</Lozenge>
            </Inline>
            <Inline space="space.200" alignBlock="center">
              <Strong>Severity:</Strong>
              <Badge appearance={SEVERITY_APPEARANCES[incident.severity] || "default"}>{incident.severity}</Badge>
            </Inline>
            {incident.serviceName && (
              <Inline space="space.200">
                <Strong>Service:</Strong>
                <Text>{incident.serviceName}</Text>
              </Inline>
            )}
            {incident.startedAt && (
              <Inline space="space.200">
                <Strong>Started:</Strong>
                <Text>{new Date(incident.startedAt).toLocaleString()}</Text>
              </Inline>
            )}
          </Stack>
        </Box>

        {incident.title && (
          <Box>
            <Strong>Summary</Strong>
            <Text>{incident.title}</Text>
          </Box>
        )}

        <Tabs id="sentinel-tabs" onChange={setTab} selected={tab}>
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
              onApprove={(id) => decide("approveRemediationAction", { remediationId: id })}
              onReject={(id, reason) => decide("rejectRemediationAction", { remediationId: id, reason })}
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
      {findings.map((f) => (
        <Box key={f.id} padding="space.100" backgroundColor="color.background.neutral">
          <Stack space="space.050">
            <Inline space="space.100">
              <Tag text={f.kind || "Finding"} />
              {f.confidence != null && <Badge>{`${(f.confidence * 100).toFixed(0)}%`}</Badge>}
            </Inline>
            <Text>{f.description}</Text>
            {f.disproof && <Text>Would be disproved if: {f.disproof}</Text>}
          </Stack>
        </Box>
      ))}
    </Stack>
  );
}

function RemediationsPanel({ remediations, incident, onApprove, onReject, actionLoading }) {
  const [reasons, setReasons] = useState({});

  if (remediations.length === 0) {
    return <Text>No fixes generated yet.</Text>;
  }

  return (
    <Stack space="space.200">
      {remediations.map((r) => (
        <Box key={r.id} padding="space.100" backgroundColor="color.background.neutral">
          <Stack space="space.100">
            <Inline space="space.200">
              <Strong>Status:</Strong>
              <Lozenge appearance={REMEDIATION_APPEARANCES[r.status] || "default"}>{r.status}</Lozenge>
              <Text>Attempt {r.attempt}</Text>
            </Inline>
            {r.explanation && <Text>{r.explanation}</Text>}
            {r.risks && <Text>Risks: {r.risks}</Text>}
            {r.branchName && <Text>Branch: {r.branchName}</Text>}
            {r.filesChanged?.length > 0 && (
              <Text>
                Files: {r.filesChanged.join(", ")} ({r.linesChanged} lines)
              </Text>
            )}
            {incident.state === "AwaitingApproval" && r.status === "Validated" && (
              <Stack space="space.100">
                <Textfield
                  name={`reason-${r.id}`}
                  placeholder="Reason, if you reject (optional)"
                  value={reasons[r.id] || ""}
                  onChange={(e) => setReasons((all) => ({ ...all, [r.id]: e.target.value }))}
                />
                <Inline space="space.100">
                  <Button appearance="primary" onClick={() => onApprove(r.id)} isDisabled={actionLoading}>
                    Approve Fix
                  </Button>
                  <Button appearance="danger" onClick={() => onReject(r.id, reasons[r.id])} isDisabled={actionLoading}>
                    Reject
                  </Button>
                </Inline>
              </Stack>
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
      {agentRuns.map((r) => (
        <Box key={r.id} padding="space.100" backgroundColor="color.background.neutral">
          <Stack space="space.050">
            <Inline space="space.200">
              <Strong>{r.agent || "Agent"}</Strong>
              <Lozenge appearance={r.status === "Succeeded" ? "success" : r.status === "Failed" ? "removed" : "inprogress"}>
                {r.status}
              </Lozenge>
              <Badge>{`${(r.inputTokens || 0) + (r.outputTokens || 0)} tokens`}</Badge>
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
