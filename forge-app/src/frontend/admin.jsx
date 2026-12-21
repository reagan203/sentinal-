import React, { useState, useEffect } from "react";
import ForgeReconciler, {
  Box,
  Stack,
  Inline,
  Heading,
  Text,
  Label,
  Textfield,
  Select,
  Button,
  SectionMessage,
  HelperMessage,
  Spinner,
} from "@forge/react";
import { invoke } from "@forge/bridge";

function AdminPage() {
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [syncing, setSyncing] = useState(false);
  const [message, setMessage] = useState(null);
  const [hasCreds, setHasCreds] = useState(false);
  const [services, setServices] = useState([]);
  const [form, setForm] = useState({
    sentinelUrl: "",
    email: "",
    password: "",
    jiraProjectKey: "",
    jiraIssueType: "",
    serviceId: "",
  });

  const set = (field) => (e) => setForm((f) => ({ ...f, [field]: e.target.value }));

  async function load() {
    setLoading(true);
    const config = await invoke("getConfig");
    setHasCreds(config.hasCreds);
    setForm((f) => ({
      ...f,
      sentinelUrl: config.baseUrl,
      jiraProjectKey: config.projectKey,
      jiraIssueType: config.issueType,
      serviceId: config.serviceId || "",
    }));
    if (config.hasCreds) setServices((await invoke("listServices")) || []);
    setLoading(false);
  }

  useEffect(() => {
    load();
  }, []);

  async function save() {
    setSaving(true);
    setMessage(null);
    const result = await invoke("configure", { ...form, serviceId: form.serviceId || null });
    setSaving(false);
    if (!result.success) {
      setMessage({ appearance: "error", text: result.error || "Saving failed." });
      return;
    }
    setForm((f) => ({ ...f, password: "" }));
    setMessage({ appearance: "success", text: "Saved." });
    await load();
  }

  async function syncNow() {
    setSyncing(true);
    setMessage(null);
    const r = await invoke("syncNow");
    setSyncing(false);
    setMessage({
      appearance: r.failed ? "warning" : "success",
      text: `Sync: ${r.created} created, ${r.updated} updated, ${r.failed} failed, out of ${r.total} incidents.`,
    });
  }

  if (loading) return <Spinner size="large" />;

  const serviceOptions = [
    { label: "Automatic (the only service, if there is one)", value: "" },
    ...services.map((s) => ({ label: `${s.name} (${s.project})`, value: s.id })),
  ];
  const selectedService = serviceOptions.find((o) => o.value === form.serviceId) || serviceOptions[0];

  return (
    <Box padding="space.200">
      <Stack space="space.300">
        <Heading size="medium">Sentinel AI SRE</Heading>

        {message && (
          <SectionMessage appearance={message.appearance}>
            <Text>{message.text}</Text>
          </SectionMessage>
        )}

        <Heading size="small">Sentinel connection</Heading>
        <Stack space="space.100">
          <Label labelFor="sentinelUrl">Sentinel API URL</Label>
          <Textfield id="sentinelUrl" name="sentinelUrl" value={form.sentinelUrl} onChange={set("sentinelUrl")} />
          <HelperMessage>For example https://your-tunnel.trycloudflare.com/api/v1</HelperMessage>
        </Stack>
        <Stack space="space.100">
          <Label labelFor="email">Sentinel account email</Label>
          <Textfield id="email" name="email" value={form.email} onChange={set("email")} />
        </Stack>
        <Stack space="space.100">
          <Label labelFor="password">Password</Label>
          <Textfield id="password" name="password" type="password" value={form.password} onChange={set("password")} />
          <HelperMessage>
            {hasCreds
              ? "Connected. Enter the URL, email and password together to change the connection."
              : "The account must be an Approver: it opens incidents and records approvals made from Jira."}
          </HelperMessage>
        </Stack>

        <Heading size="small">Jira</Heading>
        <Stack space="space.100">
          <Label labelFor="jiraProjectKey">Project key for incidents</Label>
          <Textfield id="jiraProjectKey" name="jiraProjectKey" value={form.jiraProjectKey} onChange={set("jiraProjectKey")} />
        </Stack>
        <Stack space="space.100">
          <Label labelFor="jiraIssueType">Issue type</Label>
          <Textfield id="jiraIssueType" name="jiraIssueType" value={form.jiraIssueType} onChange={set("jiraIssueType")} />
        </Stack>
        <Stack space="space.100">
          <Label labelFor="serviceId">Service for incidents raised from Jira</Label>
          <Select
            inputId="serviceId"
            options={serviceOptions}
            value={selectedService}
            onChange={(option) => setForm((f) => ({ ...f, serviceId: option ? option.value : "" }))}
          />
          <HelperMessage>Label a Jira issue sentinel-trigger to open a Sentinel incident for it.</HelperMessage>
        </Stack>

        <Inline space="space.100">
          <Button appearance="primary" onClick={save} isDisabled={saving}>
            {saving ? "Saving..." : "Save"}
          </Button>
          <Button onClick={syncNow} isDisabled={syncing || !hasCreds}>
            {syncing ? "Syncing..." : "Sync now"}
          </Button>
        </Inline>
      </Stack>
    </Box>
  );
}

ForgeReconciler.render(<AdminPage />);
