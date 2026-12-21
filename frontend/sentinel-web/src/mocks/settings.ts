import type { SecretStatus, Setting, SettingChange, Settings, SettingsHost } from '@/api/generated/model'

/**
 * The Settings page's data (PL-25), a part of SettingsCatalog.cs: one setting of each kind, in the server's
 * words. INC-1042's fixture has no settings, so these are the development defaults.
 */
const setting = (key: string, group: string, label: string, description: string, kind: Setting['kind'], value: string, more: Partial<Setting> = {}): Setting => ({
  key,
  group,
  label,
  description,
  kind,
  hosts: ['Worker'],
  value,
  runningValue: value,
  saved: false,
  restartRequired: false,
  options: kind === 'Mode' ? ['Fake', 'Real'] : [],
  minimum: null,
  maximum: null,
  updatedAt: null,
  updatedBy: null,
  ...more,
})

const defaults: readonly Setting[] = [
  setting('telemetry.mode', 'Telemetry', 'Telemetry', 'Simulated reads a recorded incident. Real reads metrics from Prometheus, and the logs and traces sent to Sentinel.', 'Mode', 'Fake', { hosts: ['Api', 'Worker'] }),
  setting('prometheus.url', 'Telemetry', 'Prometheus address', 'Where Sentinel reads metrics, as seen from the API and the worker.', 'Url', 'http://prometheus:9090', { hosts: ['Api', 'Worker'] }),
  setting('pipeline.mode', 'GitHub', 'Pull requests and deployments', 'Simulated plays them without GitHub. Real opens pull requests and starts workflows.', 'Mode', 'Fake'),
  setting('github.repository', 'GitHub', 'Default repository', 'Used when a service names no repository, for example acme/payments.', 'Text', ''),
  setting('sandbox.mode', 'Sandbox', 'Testing fixes', 'Simulated replays recorded results. Real runs the tests in a locked-down Docker container.', 'Mode', 'Fake'),
  setting('sandbox.memoryMb', 'Sandbox', 'Memory (MB)', 'For one test run.', 'Number', '1024', { minimum: 256, maximum: 1024 }),
  setting('llm.mode', 'AI model', 'AI answers', 'Simulated replays recorded answers. Real calls the provider below, which costs money.', 'Mode', 'Fake'),
  setting('llm.provider', 'AI model', 'Provider', 'Its API key must be set on the worker.', 'Choice', 'Gemini', { options: ['Gemini', 'Anthropic', 'OpenAI'] }),
  setting('llm.geminiModel', 'AI model', 'Gemini model', 'The model to call when the provider is Gemini.', 'Text', 'gemini-3.8-flash'),
  setting('llm.anthropicModel', 'AI model', 'Anthropic model', 'The model to call when the provider is Anthropic.', 'Text', 'claude-sonnet-5-5'),
  setting('llm.openaiModel', 'AI model', 'OpenAI model', 'The model to call when the provider is OpenAI.', 'Text', 'gpt-4o-mini'),
  setting('auth.registrationEnabled', 'Sign-up', 'Anyone can sign up', 'New accounts are Viewers: they can read every incident. When off, an Approver adds people.', 'Toggle', 'true', { hosts: ['Api'] }),
  setting('auth.registrationEmailDomains', 'Sign-up', 'Allowed email domains', 'Separate them with commas. Empty allows every domain. Addresses are not verified.', 'List', '', { hosts: ['Api'] }),
]

const secrets: SecretStatus[] = [
  { key: 'github.privateKey', label: 'GitHub App private key', variable: 'SENTINEL_GITHUB_PRIVATE_KEY_PATH', description: 'Signs Sentinel in to GitHub. The worker must be able to read the file.', host: 'Worker', state: 'Missing' },
  { key: 'llm.geminiKey', label: 'Gemini API key', variable: 'GEMINI_API_KEY', description: 'Needed when AI answers are real and the provider is Gemini.', host: 'Worker', state: 'Missing' },
  { key: 'llm.anthropicKey', label: 'Anthropic API key', variable: 'ANTHROPIC_API_KEY', description: 'Needed when AI answers are real and the provider is Anthropic.', host: 'Worker', state: 'Set' },
  { key: 'auth.jwtKey', label: 'Sign-in key', variable: 'SENTINEL_JWT_KEY', description: 'Signs the sessions of everyone who signs in.', host: 'Api', state: 'Set' },
]

const reported = { online: true, startedAt: '2026-11-28T08:00:00Z', reportedAt: '2026-11-28T10:00:00Z' }
const hosts: Omit<SettingsHost, 'restartRequired'>[] = [
  {
    name: 'Api',
    ...reported,
    checks: [
      { name: 'postgres', status: 'Healthy', description: 'SELECT 1 ok' },
      { name: 'prometheus', status: 'Degraded', description: 'prometheus:9090 unreachable' },
    ],
  },
  {
    name: 'Worker',
    ...reported,
    checks: [
      { name: 'postgres', status: 'Healthy', description: 'SELECT 1 ok' },
      { name: 'docker', status: 'Healthy', description: 'docker ping ok' },
    ],
  },
]

let saved = new Map<string, string>()
export const resetMockSettings = () => {
  saved = new Map()
}

export function mockSettings(savedBy: string): Settings {
  const settings = defaults.map((item) => {
    const value = saved.get(item.key)
    if (value === undefined) return item
    return { ...item, value, saved: true, restartRequired: value !== item.value, updatedAt: '2026-11-28T10:00:00Z', updatedBy: savedBy }
  })
  return {
    settings,
    secrets,
    hosts: hosts.map((host) => ({
      ...host,
      restartRequired: settings.some((item) => item.restartRequired && item.hosts.includes(host.name)),
    })),
  }
}

/** Saves like the server: all or nothing. Returns its 400 errors; only the AI key is checked here. */
export function saveMockSettings(changes: readonly SettingChange[]): Record<string, string[]> | null {
  const next = new Map(saved)
  for (const { key, value } of changes) {
    if (value === null) next.delete(key)
    else next.set(key, value)
  }
  const provider = next.get('llm.provider') ?? 'Gemini'
  const key = secrets.find((secret) => secret.key === `llm.${provider.toLowerCase()}Key`)
  if (next.get('llm.mode') === 'Real' && key?.state !== 'Set') {
    const variable = `${provider.toUpperCase()}_API_KEY`
    return { 'llm.mode': [`The worker has no ${provider} API key. Set ${variable}, restart the worker and try again.`] }
  }
  saved = next
  return null
}
