import { useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router'
import type { DetectionRule, UpdateDetectionRuleRequest } from '@/api/generated/model'
import { updateDetectionRule, useListDetectionRules } from '@/api/generated/services/services'
import { useListEnvironments } from '@/api/generated/system/system'
import { ApiError } from '@/api/http'
import { useAuth } from '@/auth/auth-context'
import { canApprove } from '@/auth/roles'
import Field, { fieldClass } from '@/components/Field'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { screens } from '@/lib/precinct'
import { servicesOf } from '@/lib/services'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import { readForm, ruleText, toForm, type RuleErrors } from './rule-form'

/**
 * When Sentinel opens an incident on its own: the detection rules of one service. Everyone can read
 * them; Approvers can change them. `?service=<serviceId>` picks the service.
 */
export default function AlertRulesPage() {
  const environments = useListEnvironments()
  const [params, setParams] = useSearchParams()
  const selectId = useId()
  const requested = params.get('service')

  return (
    <section>
      <PageHeader title={screens.alertRules.title} />
      <QueryPanel name="services" query={environments}>
        {(data) => {
          const services = servicesOf(data)
          const selected = requested ? services.find((service) => service.id === requested) : services[0]
          return (
            <div className="space-y-4">
              {services.length > 1 || (requested && !selected && services.length > 0) ? (
                <div className="flex items-center gap-2 text-sm">
                  <label htmlFor={selectId} className="text-muted-foreground">
                    Service
                  </label>
                  <select
                    id={selectId}
                    value={selected?.id ?? ''}
                    onChange={(event) => setParams({ service: event.target.value })}
                    className="h-8 rounded-md border bg-background px-2 text-sm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
                  >
                    {selected ? null : (
                      <option value="" disabled>
                        Choose a service
                      </option>
                    )}
                    {services.map((service) => (
                      <option key={service.id} value={service.id}>
                        {service.name}
                      </option>
                    ))}
                  </select>
                </div>
              ) : null}
              {selected ? (
                <ServiceRules key={selected.id} serviceId={selected.id} serviceName={selected.name} />
              ) : (
                <Card className="p-6">
                  <h2 className="text-lg font-semibold">{requested ? 'Service not found' : 'No services yet'}</h2>
                  <p className="mt-1 text-sm text-muted-foreground">
                    {requested ? 'No service has this id.' : 'Alert rules belong to a service, and there is none yet.'}
                  </p>
                </Card>
              )}
            </div>
          )
        }}
      </QueryPanel>
    </section>
  )
}

function ServiceRules({ serviceId, serviceName }: { serviceId: string; serviceName: string }) {
  const { user } = useAuth()
  const editable = canApprove(user?.role)
  const rules = useListDetectionRules(serviceId)
  return (
    <div className="space-y-4">
      <p className="text-sm text-muted-foreground">
        Sentinel opens an incident for <span className="font-medium text-foreground">{serviceName}</span> when a reading
        stays above its limit. {editable ? null : 'Changing a rule needs the Approver role.'}
      </p>
      <QueryPanel name="alert rules" query={rules}>
        {(data) =>
          data.length === 0 ? (
            <Card className="p-6 text-sm text-muted-foreground">This service has no alert rules.</Card>
          ) : (
            <ul aria-label="Alert rules" className="grid items-start gap-4 lg:grid-cols-3">
              {data.map((rule) => (
                <li key={rule.id} className="min-w-0">
                  <RuleCard rule={rule} editable={editable} />
                </li>
              ))}
            </ul>
          )
        }
      </QueryPanel>
    </div>
  )
}

function saveError(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Could not save the rule. Check your connection and try again.'
  if (error.isForbidden) return 'Only an Approver can change alert rules.'
  if (error.isNotFound) return 'This rule no longer exists.'
  if (error.status === 400) return Object.values(error.fieldErrors ?? {}).flat().join(' ') || 'Check the values and try again.'
  return `Could not save the rule (HTTP ${error.status}). Try again.`
}

function RuleCard({ rule, editable }: { rule: DetectionRule; editable: boolean }) {
  const text = ruleText[rule.kind]
  const titleId = useId()
  return (
    <Card className="p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 id={titleId} className="font-semibold">
          {text.title}
        </h2>
        <Badge variant={rule.enabled ? 'healthy' : 'outline'}>{rule.enabled ? 'On' : 'Off'}</Badge>
      </div>
      <p className="mt-1 text-sm text-muted-foreground">{text.description}</p>
      {editable ? <RuleEditor rule={rule} titleId={titleId} /> : <RuleValues rule={rule} />}
    </Card>
  )
}

function RuleValues({ rule }: { rule: DetectionRule }) {
  const form = toForm(rule)
  const rows = [
    ['Limit', `${form.threshold} ${ruleText[rule.kind].unit}`],
    ['For', `${form.windows} ${rule.windows === 1 ? 'minute' : 'minutes'} in a row`],
    ['Minimum traffic', rule.minRequests === 0 ? 'None' : `${form.minRequests} requests a minute`],
  ]
  return (
    <dl className="mt-4 space-y-2 text-sm">
      {rows.map(([label, value]) => (
        <div key={label} className="flex justify-between gap-3">
          <dt className="text-muted-foreground">{label}</dt>
          <dd>{value}</dd>
        </div>
      ))}
    </dl>
  )
}

function RuleEditor({ rule, titleId }: { rule: DetectionRule; titleId: string }) {
  const queryClient = useQueryClient()
  const saved = toForm(rule)
  // Only what the user changed, so a refresh of the rule still shows in the untouched fields.
  const [edits, setEdits] = useState<Partial<typeof saved>>({})
  const [errors, setErrors] = useState<RuleErrors>({})
  const form = { ...saved, ...edits }
  const dirty = (Object.keys(saved) as (keyof typeof saved)[]).some((key) => form[key] !== saved[key])

  const save = useMutation({
    mutationFn: (request: UpdateDetectionRuleRequest) => updateDetectionRule(rule.serviceId, rule.id, request),
    // The rules also set the health and the meters on Overview. Wait for them, so the old values never flash.
    onSuccess: async () => {
      await queryClient.invalidateQueries({
        predicate: ({ queryKey }: { queryKey: QueryKey }) =>
          typeof queryKey[0] === 'string' &&
          (queryKey[0].startsWith(`/services/${rule.serviceId}/`) || queryKey[0] === '/environments'),
      })
      setEdits({})
    },
  })

  const change = (next: Partial<typeof saved>) => {
    setEdits((current) => ({ ...current, ...next }))
    setErrors({})
    if (!save.isPending) save.reset()
  }

  const onSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (save.isPending) return
    const result = readForm(rule.kind, form)
    setErrors(result.errors ?? {})
    if (result.request) save.mutate(result.request)
  }

  const number = (key: 'threshold' | 'minRequests' | 'windows', label: string, hint?: string) => (
    <Field label={label} hint={hint} error={errors[key]}>
      {(props) => (
        <input
          {...props}
          inputMode="decimal"
          autoComplete="off"
          value={form[key]}
          disabled={save.isPending}
          onChange={(event) => change({ [key]: event.target.value })}
          className={`${fieldClass} h-9`}
        />
      )}
    </Field>
  )

  return (
    <form noValidate aria-labelledby={titleId} onSubmit={onSubmit} aria-busy={save.isPending} className="mt-4 space-y-4">
      {number('threshold', `Limit (${ruleText[rule.kind].unit})`)}
      {number('windows', 'Minutes in a row', 'How long the reading must stay above the limit.')}
      {number('minRequests', 'Minimum requests a minute', 'With less traffic the rule stays quiet. 0 means no minimum.')}
      <label className="flex items-center gap-2 text-sm">
        <input
          type="checkbox"
          checked={form.enabled}
          disabled={save.isPending}
          onChange={(event) => change({ enabled: event.target.checked })}
          className="size-4 accent-primary"
        />
        Rule is on
      </label>
      {save.isError ? (
        <p role="alert" className="text-sm text-status-critical">
          {saveError(save.error)}
        </p>
      ) : null}
      <div className="flex flex-wrap items-center gap-2">
        <Button type="submit" size="sm" disabled={!dirty || save.isPending}>
          {save.isPending ? 'Saving…' : 'Save'}
        </Button>
        {dirty && !save.isPending ? (
          <Button type="button" size="sm" variant="outline" onClick={() => { setEdits({}); setErrors({}); save.reset() }}>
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
  )
}
