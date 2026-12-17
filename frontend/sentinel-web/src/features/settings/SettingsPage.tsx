import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import type {
  SecretState,
  SecretStatus,
  Setting,
  SettingChange,
  SettingHost,
  Settings,
  SettingsCheck,
  SettingsHost,
} from '@/api/generated/model'
import { getGetSettingsQueryKey, updateSettings, useGetSettings } from '@/api/generated/settings/settings'
import { ApproverOnly } from '@/auth/guards'
import Field, { fieldClass } from '@/components/Field'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { describeError, fieldErrorsOf } from '@/lib/api-error'
import { formatDateTime } from '@/lib/format'
import { screens } from '@/lib/precinct'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import { displayValue, groupSettings, optionsOf, visibleSettings } from './settings-form'

/** Often enough to see a restarted process report back. */
const REFRESH_MS = 15_000

const hostNames: Record<SettingHost, string> = { Api: 'API', Worker: 'Worker' }

/**
 * How Sentinel itself is set up (PL-25): which integrations are real, where they are, and who may sign
 * up. Approvers only, reads included. Secrets stay in the environment; the page says which are set.
 */
export default function SettingsPage() {
  return (
    <section>
      <PageHeader title={screens.settings.title} />
      <ApproverOnly
        fallback={
          <Card className="p-6">
            <h2 className="text-lg font-semibold">Approvers only</h2>
            <p className="mt-1 text-sm text-muted-foreground">Reading and changing the settings need the Approver role.</p>
          </Card>
        }
      >
        <SettingsPanel />
      </ApproverOnly>
    </section>
  )
}

function SettingsPanel() {
  const query = useGetSettings({ query: { refetchInterval: REFRESH_MS } })
  return (
    <QueryPanel name="settings" query={query}>
      {(data) => (
        <div className="space-y-4">
          <RestartNotice hosts={data.hosts} />
          <ul aria-label="Processes" className="grid items-start gap-4 lg:grid-cols-2">
            {data.hosts.map((host) => (
              <li key={host.name} className="min-w-0">
                <HostCard host={host} />
              </li>
            ))}
          </ul>
          {groupSettings(data.settings).map(([group, settings]) => (
            <GroupCard key={group} group={group} settings={settings} />
          ))}
          <SecretsCard secrets={data.secrets} />
        </div>
      )}
    </QueryPanel>
  )
}

function RestartNotice({ hosts }: { hosts: readonly SettingsHost[] }) {
  const waiting = hosts.filter((host) => host.restartRequired).map((host) => hostNames[host.name])
  return (
    <div className="max-w-3xl space-y-2 text-sm">
      <p className="text-muted-foreground">
        A saved value wins over the environment and applies after a restart. Change a mode only when no incident is being
        worked on.
      </p>
      {/* Always in the page, so a screen reader hears it when a save makes it appear. */}
      <p role="status" className="font-medium text-status-degraded empty:hidden">
        {waiting.length > 0 ? `Restart needed: ${waiting.join(' and ')}. Until then the old values stay in use.` : ''}
      </p>
    </div>
  )
}

function HostCard({ host }: { host: SettingsHost }) {
  return (
    <Card className="p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="font-semibold">{hostNames[host.name]}</h2>
        <div className="flex flex-wrap gap-1">
          {host.restartRequired ? <Badge variant="degraded">Restart needed</Badge> : null}
          <Badge variant={host.online ? 'healthy' : 'critical'}>{host.online ? 'Running' : 'Not running'}</Badge>
        </div>
      </div>
      <p className="mt-1 text-sm text-muted-foreground">{hostText(host)}</p>
      {host.checks.length > 0 ? (
        <ul aria-label={`${hostNames[host.name]} checks`} className="mt-3 space-y-2 text-sm">
          {host.checks.map((check) => (
            <CheckRow key={check.name} check={check} />
          ))}
        </ul>
      ) : null}
    </Card>
  )
}

function hostText(host: SettingsHost): string {
  if (!host.reportedAt) return host.online ? 'Its first report is on the way.' : 'It has never reported.'
  if (!host.online) return `Last heard from ${formatDateTime(host.reportedAt)}.`
  return host.startedAt ? `Started ${formatDateTime(host.startedAt)}.` : ''
}

const checkNames: Record<string, string> = {
  postgres: 'Database',
  prometheus: 'Prometheus',
  collector: 'OpenTelemetry Collector',
  'github-token': 'GitHub sign-in',
  docker: 'Docker',
  'job-loop': 'Job loop',
}

function CheckRow({ check }: { check: SettingsCheck }) {
  const healthy = check.status === 'Healthy'
  return (
    <li className="flex flex-wrap items-center justify-between gap-x-3 gap-y-1">
      <span>{checkNames[check.name] ?? check.name}</span>
      <span className="flex min-w-0 flex-wrap items-center gap-2">
        {healthy || !check.description ? null : (
          <span className="text-xs text-muted-foreground [overflow-wrap:anywhere]">{check.description}</span>
        )}
        <Badge variant={healthy ? 'healthy' : check.status === 'Unhealthy' ? 'critical' : 'degraded'}>
          {healthy ? 'OK' : 'Problem'}
        </Badge>
      </span>
    </li>
  )
}

function GroupCard({ group, settings }: { group: string; settings: readonly Setting[] }) {
  const queryClient = useQueryClient()
  const titleId = useId()
  // Only what the user changed, so a refresh still shows in the untouched fields.
  const [edits, setEdits] = useState<Record<string, string>>({})

  const save = useMutation({
    mutationFn: (changes: SettingChange[]) => updateSettings({ changes }),
    onSuccess: (next: Settings, changes) => {
      queryClient.setQueryData(getGetSettingsQueryKey(), next)
      const done = new Set(changes.map((change) => change.key))
      setEdits((current) => Object.fromEntries(Object.entries(current).filter(([key]) => !done.has(key))))
    },
  })

  const valueOf = (setting: Setting) => edits[setting.key] ?? setting.value
  const shown = visibleSettings(settings, valueOf)
  const changes = shown
    .filter((setting) => valueOf(setting) !== setting.value)
    .map((setting) => ({ key: setting.key, value: valueOf(setting) }))
  const errors = fieldErrorsOf(save.error, settings.map((setting) => setting.key))
  const fieldsExplainIt = Object.keys(errors).length > 0

  const change = (key: string, value: string) => {
    setEdits((current) => ({ ...current, [key]: value }))
    if (!save.isPending) save.reset()
  }

  const onSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (changes.length > 0 && !save.isPending) save.mutate(changes)
  }

  return (
    <Card className="p-4">
      <h2 id={titleId} className="font-semibold">
        {group}
      </h2>
      <form noValidate aria-labelledby={titleId} aria-busy={save.isPending} onSubmit={onSubmit} className="mt-4 space-y-4">
        <div className="grid items-start gap-x-6 gap-y-5 md:grid-cols-2">
          {shown.map((setting) => (
            <div key={setting.key} className="min-w-0 space-y-1.5">
              <Field label={setting.label} hint={setting.description} error={errors[setting.key]}>
                {(props) => (
                  <SettingInput
                    {...props}
                    setting={setting}
                    value={valueOf(setting)}
                    disabled={save.isPending}
                    onChange={(value) => change(setting.key, value)}
                  />
                )}
              </Field>
              <SettingOrigin
                setting={setting}
                disabled={save.isPending}
                onReset={() => save.mutate([{ key: setting.key, value: null }])}
              />
            </div>
          ))}
        </div>
        {save.isError ? (
          <p role="alert" className="text-sm text-status-critical">
            {fieldsExplainIt ? 'Nothing was saved. See the marked fields.' : describeError(save.error, 'save the settings')}
          </p>
        ) : null}
        <div className="flex flex-wrap items-center gap-2">
          <Button type="submit" size="sm" disabled={changes.length === 0 || save.isPending} aria-label={`Save ${group}`}>
            {save.isPending ? 'Saving…' : 'Save'}
          </Button>
          {changes.length > 0 && !save.isPending ? (
            <Button
              type="button"
              size="sm"
              variant="outline"
              onClick={() => {
                setEdits({})
                save.reset()
              }}
            >
              Undo changes
            </Button>
          ) : null}
          {save.isSuccess ? (
            <p role="status" className="text-sm text-status-healthy">
              Saved.
            </p>
          ) : null}
        </div>
      </form>
    </Card>
  )
}

interface SettingInputProps {
  id: string
  'aria-invalid': true | undefined
  'aria-describedby': string | undefined
  setting: Setting
  value: string
  disabled: boolean
  onChange: (value: string) => void
}

function SettingInput({ setting, value, onChange, ...props }: SettingInputProps) {
  const options = optionsOf(setting)
  if (options.length > 0) {
    return (
      <select {...props} value={value} onChange={(event) => onChange(event.target.value)} className={`${fieldClass} h-9`}>
        {/* An operator's own value from the environment may not be one of ours; show it as it is. */}
        {options.some((option) => option.value === value) ? null : <option value={value}>{value}</option>}
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
    )
  }
  return (
    <input
      {...props}
      value={value}
      inputMode={setting.kind === 'Number' ? 'decimal' : setting.kind === 'Url' ? 'url' : undefined}
      autoComplete="off"
      spellCheck={false}
      onChange={(event) => onChange(event.target.value)}
      className={`${fieldClass} h-9`}
    />
  )
}

/** Where the value comes from, what is in use until the restart, and the way back to the environment's value. */
function SettingOrigin({ setting, disabled, onReset }: { setting: Setting; disabled: boolean; onReset: () => void }) {
  if (!setting.saved && !setting.restartRequired) return null
  return (
    <div className="space-y-1 text-xs text-muted-foreground">
      {setting.restartRequired && setting.runningValue !== null ? (
        <p className="text-status-degraded [overflow-wrap:anywhere]">
          In use until the restart: {displayValue(setting, setting.runningValue)}
        </p>
      ) : null}
      {setting.saved ? (
        <p className="flex flex-wrap items-center gap-x-2">
          <span>
            Saved{setting.updatedBy ? ` by ${setting.updatedBy}` : ''}
            {setting.updatedAt ? `, ${formatDateTime(setting.updatedAt)}` : ''}
          </span>
          <button
            type="button"
            disabled={disabled}
            aria-label={`Use the environment's value: ${setting.label}`}
            onClick={onReset}
            className="rounded-sm font-medium text-foreground underline underline-offset-4 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:opacity-60"
          >
            Use the environment's value
          </button>
        </p>
      ) : null}
    </div>
  )
}

const secretStates: Record<SecretState, { label: string; variant: 'healthy' | 'outline' | 'degraded' }> = {
  Set: { label: 'Set', variant: 'healthy' },
  Missing: { label: 'Not set', variant: 'outline' },
  Unknown: { label: 'Unknown', variant: 'degraded' },
}

function SecretsCard({ secrets }: { secrets: readonly SecretStatus[] }) {
  const titleId = useId()
  return (
    <Card className="p-4">
      <h2 id={titleId} className="font-semibold">
        Secrets
      </h2>
      <p className="mt-1 max-w-3xl text-sm text-muted-foreground">
        Secrets stay in the environment of the process that uses them, so they cannot be read or changed here. Set the
        variable and restart.
      </p>
      <ul aria-labelledby={titleId} className="mt-3 divide-y">
        {secrets.map((secret) => (
          <li key={secret.key} className="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 py-2.5 text-sm">
            <div className="min-w-0">
              <p className="font-medium">{secret.label}</p>
              <p className="text-xs text-muted-foreground">
                {secret.description} <span className="font-mono [overflow-wrap:anywhere]">{secret.variable}</span> (
                {hostNames[secret.host]})
              </p>
            </div>
            <Badge variant={secretStates[secret.state].variant}>{secretStates[secret.state].label}</Badge>
          </li>
        ))}
      </ul>
    </Card>
  )
}
