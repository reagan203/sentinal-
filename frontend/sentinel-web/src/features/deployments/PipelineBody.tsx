import { ExternalLink } from 'lucide-react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import QueryPanel from '../../components/QueryPanel'
import { safeHttpsUrl } from '@/lib/links'
import { isWaitingForApproval, stageStatus, type Stage } from './pipeline'

interface PipelineBodyProps {
  incidentKnown: boolean
  incidentKey: string | undefined
  fixKnown: boolean
  hasFix: boolean
  pipeline: { data: unknown; isError: boolean; isFetching: boolean; refetch: () => unknown }
  pipelineMissing: boolean
  stages: Stage[]
  pullRequestUrl: string | null
  pullRequestNumber: number | undefined
  errors: ({ name: string; retry: () => void } | null)[]
}

function LoadingPipeline() {
  return (
    <div role="status">
      <span className="sr-only">Loading pipeline…</span>
      <div className="h-16 animate-pulse rounded-md bg-muted/70 motion-reduce:animate-none" aria-hidden="true" />
    </div>
  )
}

/** The fix's way through GitHub: its pull request and the stages, or why there are none. */
export default function PipelineBody(props: PipelineBodyProps) {
  const failed = props.errors.filter((e) => e !== null)
  if (failed.length > 0) {
    return (
      <div className="space-y-2">
        {failed.map((error) => (
          <div key={error.name} role="alert" className="flex flex-wrap items-center gap-3 text-sm">
            <p>Could not load {error.name}.</p>
            <Button variant="outline" size="sm" onClick={error.retry}>
              Retry
            </Button>
          </div>
        ))}
      </div>
    )
  }
  if (!props.incidentKnown || !props.fixKnown) {
    return <LoadingPipeline />
  }
  if (!props.incidentKey) {
    return <p className="text-sm text-muted-foreground">No incident for this service, so no fix pipeline has run.</p>
  }
  if (!props.hasFix) {
    return <p className="text-sm text-muted-foreground">No fix has been proposed for {props.incidentKey} yet.</p>
  }
  if (props.pipeline.isError && !props.pipelineMissing && props.stages.length === 0) {
    return (
      <QueryPanel name="pipeline" query={props.pipeline}>
        {() => null}
      </QueryPanel>
    )
  }
  if (props.pipeline.data === undefined && !props.pipelineMissing && props.stages.length === 0) {
    return <LoadingPipeline />
  }
  return (
    <div className="space-y-3">
      {props.pullRequestNumber !== undefined ? (
        <p className="text-sm">
          {props.pullRequestUrl ? (
            <a
              href={props.pullRequestUrl}
              target="_blank"
              rel="noopener noreferrer"
              className="inline-flex items-center gap-1 underline underline-offset-4"
            >
              Pull request #{props.pullRequestNumber}
              <ExternalLink className="size-3" aria-hidden="true" />
              <span className="sr-only"> (opens in a new tab)</span>
            </a>
          ) : (
            <>Pull request #{props.pullRequestNumber}</>
          )}
        </p>
      ) : null}
      {props.stages.length === 0 ? (
        <p className="text-sm text-muted-foreground">No pipeline stages reported yet.</p>
      ) : (
        <ol aria-label="Pipeline stages" className="space-y-2">
          {props.stages.map((stage) => (
            <StageItem key={stage.key} stage={stage} />
          ))}
        </ol>
      )}
    </div>
  )
}

function StageItem({ stage }: { stage: Stage }) {
  const { label, tone } = stageStatus(stage)
  const waiting = isWaitingForApproval(stage)
  const href = waiting ? safeHttpsUrl(stage.url) : null
  return (
    // A waiting stage is marked by its border only: a tinted row under the tinted degraded badge
    // fails text contrast in the day theme (axe color-contrast, UI-09 browser check).
    <li
      data-waiting={waiting || undefined}
      className={waiting ? 'rounded-md border-2 border-status-degraded/60 p-3 text-sm' : 'rounded-md border p-3 text-sm'}
    >
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="min-w-0 font-mono text-xs [overflow-wrap:anywhere]">
          {stage.workflow}
          {stage.job ? ` · ${stage.job}` : ''}
        </span>
        <Badge variant={tone}>
          <span className="sr-only">Status: </span>
          {label}
        </Badge>
      </div>
      {waiting ? (
        <p className="mt-2">
          Waiting for approval in GitHub.{' '}
          {href ? (
            <a
              href={href}
              target="_blank"
              rel="noopener noreferrer"
              className="inline-flex items-center gap-1 font-medium underline underline-offset-4"
            >
              Review the deployment in GitHub
              <ExternalLink className="size-3" aria-hidden="true" />
              <span className="sr-only"> (opens in a new tab)</span>
            </a>
          ) : (
            <span className="text-muted-foreground">GitHub did not provide a link.</span>
          )}
        </p>
      ) : null}
    </li>
  )
}
