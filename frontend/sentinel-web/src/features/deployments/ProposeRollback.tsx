import { useMutation } from '@tanstack/react-query'
import { Undo2 } from 'lucide-react'
import { useState, type FormEvent } from 'react'
import { proposeRollback } from '@/api/generated/deployments/deployments'
import type { Deployment, EnvironmentStatus, RollbackRequest } from '@/api/generated/model'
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
import { earlierVersions } from './rollback-versions'

const REASON_MAX = 2000

function proposeError(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Could not propose the rollback. Check your connection and try again.'
  if (error.isForbidden) return 'Only an Approver can propose a rollback.'
  if (error.isNotFound) return error.problem?.detail ?? 'This environment no longer exists.'
  // No earlier version passed its recovery check, or the chosen one did not.
  if (error.isConflict) return error.problem?.detail ?? 'There is no version to roll back to.'
  if (error.status === 400) return Object.values(error.fieldErrors ?? {}).flat().join(' ') || 'Check the form and try again.'
  return `Could not propose the rollback (HTTP ${error.status}). Try again.`
}

/**
 * Proposes a rollback by hand (POST /services/{id}/rollback). Nothing is deployed yet: the proposal
 * appears in the Rollback card, where an Approver approves it. The server picks or checks the target,
 * which must have passed its recovery check.
 */
export default function ProposeRollback({
  serviceId,
  environments,
  deployments,
  onProposed,
}: {
  serviceId: string
  environments: readonly EnvironmentStatus[]
  deployments: readonly Deployment[]
  onProposed: () => void
}) {
  const deployed = environments.filter((env) => env.currentVersion !== null)
  const [open, setOpen] = useState(false)
  const [environmentName, setEnvironmentName] = useState('')
  const [reasonError, setReasonError] = useState<string>()
  const propose = useMutation({
    mutationFn: (request: RollbackRequest) => proposeRollback(serviceId, request),
    onSuccess: () => {
      setOpen(false)
      onProposed()
    },
  })

  // Production when there is one: that is where a bad release hurts.
  const environment =
    deployed.find((env) => env.name === environmentName) ?? deployed.find((env) => env.name === 'production') ?? deployed[0]
  if (!environment) return null

  const onSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (propose.isPending) return
    const form = new FormData(event.currentTarget)
    const reason = String(form.get('reason') ?? '').trim()
    setReasonError(reason ? undefined : 'Say why it should be rolled back.')
    if (!reason) return
    propose.mutate({
      environment: environment.name as RollbackRequest['environment'],
      targetVersion: String(form.get('targetVersion') ?? '') || null,
      reason,
    })
  }

  return (
    <ApproverOnly>
      <Dialog
        open={open}
        onOpenChange={(next) => {
          if (propose.isPending) return
          if (next) {
            propose.reset()
            setReasonError(undefined)
          }
          setOpen(next)
        }}
      >
        <DialogTrigger asChild>
          <Button size="sm" variant="outline">
            <Undo2 aria-hidden="true" />
            Propose a rollback
          </Button>
        </DialogTrigger>
        <DialogContent showCloseButton={!propose.isPending}>
          <form noValidate onSubmit={onSubmit} className="grid gap-4" aria-busy={propose.isPending}>
            <DialogHeader>
              <DialogTitle>Propose a rollback</DialogTitle>
              <DialogDescription>
                Nothing is rolled back yet. The proposal appears on this page and starts once an Approver approves it.
              </DialogDescription>
            </DialogHeader>
            <Field label="Environment" hint={`Running version ${environment.currentVersion} now.`}>
              {(props) => (
                <select
                  {...props}
                  value={environment.name}
                  onChange={(event) => setEnvironmentName(event.target.value)}
                  className={`${fieldClass} h-9`}
                >
                  {deployed.map((env) => (
                    <option key={env.id} value={env.name}>
                      {env.name}
                    </option>
                  ))}
                </select>
              )}
            </Field>
            <Field label="Return to" hint="Only a version that passed its recovery check can be used.">
              {(props) => (
                <select
                  {...props}
                  // Another environment has other versions, so the choice starts again.
                  key={environment.name}
                  name="targetVersion"
                  defaultValue=""
                  className={`${fieldClass} h-9`}
                >
                  <option value="">Latest verified version</option>
                  {earlierVersions(deployments, environment).map((version) => (
                    <option key={version} value={version}>
                      {version}
                    </option>
                  ))}
                </select>
              )}
            </Field>
            <Field label="Reason" error={reasonError}>
              {(props) => (
                <textarea
                  {...props}
                  name="reason"
                  required
                  rows={3}
                  maxLength={REASON_MAX}
                  className={`${fieldClass} py-2`}
                  onChange={() => setReasonError(undefined)}
                />
              )}
            </Field>
            {propose.isError ? (
              <p role="alert" className="text-sm text-status-critical">
                {proposeError(propose.error)}
              </p>
            ) : null}
            <DialogFooter>
              <Button type="button" variant="outline" onClick={() => setOpen(false)} disabled={propose.isPending}>
                Cancel
              </Button>
              <Button type="submit" disabled={propose.isPending}>
                {propose.isPending ? 'Proposing…' : 'Propose rollback'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>
    </ApproverOnly>
  )
}
