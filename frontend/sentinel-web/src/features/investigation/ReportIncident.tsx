import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Siren } from 'lucide-react'
import { useState } from 'react'
import { useNavigate } from 'react-router'
import { createIncident } from '@/api/generated/incidents/incidents'
import {
  createIncidentRequestTitleMax as TITLE_MAX,
  Severity,
  type CreateIncidentRequest,
} from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ApproverOnly } from '@/auth/guards'
import Field, { fieldClass } from '@/components/Field'
import FormDialog from '@/components/FormDialog'
import { Button } from '@/components/ui/button'
import { invalidatePaths } from '@/lib/query-paths'
import type { ServiceName } from '@/lib/services'

function reportError(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Could not report the incident. Check your connection and try again.'
  if (error.isForbidden) return 'Only an Approver can report an incident.'
  if (error.isNotFound) return 'This service no longer exists.'
  if (error.isInvalid) return error.fieldText || 'Check the form and try again.'
  return `Could not report the incident (HTTP ${error.status}). Try again.`
}

/**
 * Opens an incident by hand (POST /incidents) for a problem no alert rule has caught. It only opens it:
 * the incident page, where this leads, has the button that starts the investigation.
 */
export default function ReportIncident({ services }: { services: readonly ServiceName[] }) {
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const [open, setOpen] = useState(false)
  const [titleError, setTitleError] = useState<string>()
  const report = useMutation({
    mutationFn: (request: CreateIncidentRequest) => createIncident(request),
    onSuccess: (incident) => {
      void invalidatePaths(queryClient, 'overview', '/incidents')
      setOpen(false)
      void navigate(`/incidents/${incident.key}`)
    },
  })

  if (services.length === 0) return null

  const onSubmit = (form: FormData) => {
    const title = String(form.get('title') ?? '').trim()
    setTitleError(title ? undefined : 'Say what is wrong.')
    if (!title) return
    report.mutate({ serviceId: String(form.get('serviceId')), title, severity: form.get('severity') as Severity })
  }

  return (
    <ApproverOnly>
      <FormDialog
        trigger={
          <Button size="sm" variant="outline">
            <Siren aria-hidden="true" />
            Report an incident
          </Button>
        }
        title="Report an incident"
        description="For a problem Sentinel has not detected itself. You can start the investigation from the incident page."
        submitLabel="Report incident"
        pendingLabel="Reporting…"
        open={open}
        onOpenChange={(next) => {
          if (next) {
            report.reset()
            setTitleError(undefined)
          }
          setOpen(next)
        }}
        pending={report.isPending}
        error={report.isError ? reportError(report.error) : null}
        onSubmit={onSubmit}
      >
        <Field label="Service">
          {(props) => (
            <select {...props} name="serviceId" defaultValue={services[0].id} className={`${fieldClass} h-9`}>
              {services.map((service) => (
                <option key={service.id} value={service.id}>
                  {service.name}
                </option>
              ))}
            </select>
          )}
        </Field>
        <Field label="What is wrong" error={titleError}>
          {(props) => (
            <input
              {...props}
              name="title"
              required
              maxLength={TITLE_MAX}
              autoComplete="off"
              className={`${fieldClass} h-9`}
              onChange={() => setTitleError(undefined)}
            />
          )}
        </Field>
        <Field label="Severity">
          {(props) => (
            <select {...props} name="severity" defaultValue={Severity.enum.Medium} className={`${fieldClass} h-9`}>
              {Severity.options.map((severity) => (
                <option key={severity} value={severity}>
                  {severity}
                </option>
              ))}
            </select>
          )}
        </Field>
      </FormDialog>
    </ApproverOnly>
  )
}
