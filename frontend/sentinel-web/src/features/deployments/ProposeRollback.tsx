import { useMutation } from '@tanstack/react-query'
import { Undo2 } from 'lucide-react'
import { useState } from 'react'
import { proposeRollback } from '@/api/generated/deployments/deployments'
import {
  rollbackRequestReasonMax as REASON_MAX,
  type Deployment,
  type EnvironmentStatus,
  type RollbackRequest,
} from '@/api/generated/model'
import { ApiError } from '@/api/http'
import { ApproverOnly } from '@/auth/guards'
import Field, { fieldClass } from '@/components/Field'
import FormDialog from '@/components/FormDialog'
import { Button } from '@/components/ui/button'
import { PRODUCTION, type EnvironmentName } from '@/lib/environments'
import { earlierVersions } from './rollback-versions'

function proposeError(error: unknown): string {
  if (!(error instanceof ApiError)) return 'Could not propose the rollback. Check your connection and try again.'
  if (error.isForbidden) return 'Only an Approver can propose a rollback.'
  if (error.isNotFound) return error.problem?.detail ?? 'This environment no longer exists.'
  // No earlier version passed its recovery check, or the chosen one did not.
  if (error.isConflict) return error.problem?.detail ?? 'There is no version to roll back to.'
  if (error.isInvalid) return error.fieldText || 'Check the form and try again.'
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
    deployed.find((env) => env.name === environmentName) ?? deployed.find((env) => env.name === PRODUCTION) ?? deployed[0]
  if (!environment) return null

  const onSubmit = (form: FormData) => {
    const reason = String(form.get('reason') ?? '').trim()
    setReasonError(reason ? undefined : 'Say why it should be rolled back.')
    if (!reason) return
    propose.mutate({
      environment: environment.name as EnvironmentName,
      targetVersion: String(form.get('targetVersion') ?? '') || null,
      reason,
    })
  }

  return (
    <ApproverOnly>
      <FormDialog
        trigger={
          <Button size="sm" variant="outline">
            <Undo2 aria-hidden="true" />
            Propose a rollback
          </Button>
        }
        title="Propose a rollback"
        description="Nothing is rolled back yet. The proposal appears on this page and starts once an Approver approves it."
        submitLabel="Propose rollback"
        pendingLabel="Proposing…"
        open={open}
        onOpenChange={(next) => {
          if (next) {
            propose.reset()
            setReasonError(undefined)
          }
          setOpen(next)
        }}
        pending={propose.isPending}
        error={propose.isError ? proposeError(propose.error) : null}
        onSubmit={onSubmit}
      >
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
      </FormDialog>
    </ApproverOnly>
  )
}
