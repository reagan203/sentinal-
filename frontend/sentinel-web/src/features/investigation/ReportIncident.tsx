import { useMutation, useQueryClient, type QueryKey } from '@tanstack/react-query'
import { Siren } from 'lucide-react'
import { useState, type FormEvent } from 'react'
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
import { Button } from '@/components/ui/button'
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from '@/components/ui/dialog'
import type { ServiceName } from '@/lib/services'

function reportError(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Could not report the incident. Check your connection and try again.'
  if (error.isForbidden) return 'Only an Approver can report an incident.'
  if (error.isNotFound) return 'This service no longer exists.'
  if (error.status === 400) return Object.values(error.fieldErrors ?? {}).flat().join(' ') || 'Check the form and try again.'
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
      void queryClient.invalidateQueries({
        predicate: ({ queryKey }: { queryKey: QueryKey }) =>
          queryKey[0] === 'overview' || (typeof queryKey[0] === 'string' && queryKey[0].startsWith('/incidents')),
      })
      setOpen(false)
      void navigate(`/incidents/${incident.key}`)
    },
  })

  if (services.length === 0) return null

  const onSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (report.isPending) return
    const form = new FormData(event.currentTarget)
    const title = String(form.get('title') ?? '').trim()
    setTitleError(title ? undefined : 'Say what is wrong.')
    if (!title) return
    report.mutate({ serviceId: String(form.get('serviceId')), title, severity: form.get('severity') as Severity })
  }

  return (
    <ApproverOnly>
      <Dialog
        open={open}
        onOpenChange={(next) => {
          if (report.isPending) return
          if (next) {
            report.reset()
            setTitleError(undefined)
          }
          setOpen(next)
        }}
      >
        <DialogTrigger asChild>
          <Button size="sm" variant="outline">
            <Siren aria-hidden="true" />
            Report an incident
          </Button>
        </DialogTrigger>
        <DialogContent showCloseButton={!report.isPending}>
          <form noValidate onSubmit={onSubmit} className="grid gap-4" aria-busy={report.isPending}>
            <DialogHeader>
              <DialogTitle>Report an incident</DialogTitle>
              <DialogDescription>
                For a problem Sentinel has not detected itself. You can start the investigation from the incident page.
              </DialogDescription>
            </DialogHeader>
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
            {report.isError ? (
              <p role="alert" className="text-sm text-status-critical">
                {reportError(report.error)}
              </p>
            ) : null}
            <DialogFooter>
              <Button type="button" variant="outline" onClick={() => setOpen(false)} disabled={report.isPending}>
                Cancel
              </Button>
              <Button type="submit" disabled={report.isPending}>
                {report.isPending ? 'Reporting…' : 'Report incident'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>
    </ApproverOnly>
  )
}
