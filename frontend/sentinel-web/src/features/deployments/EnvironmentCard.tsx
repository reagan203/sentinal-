import type { EnvironmentStatus, HealthStatus } from '@/api/generated/model'
import { Badge } from '@/components/ui/badge'
import { formatDateTime } from '@/lib/format'

const healthVariant: Record<HealthStatus, 'healthy' | 'degraded' | 'critical' | 'outline'> = {
  Unknown: 'outline',
  Healthy: 'healthy',
  Degraded: 'degraded',
  Critical: 'critical',
}

/** What runs in one environment, and how healthy it is. */
export default function EnvironmentCard({ env }: { env: EnvironmentStatus }) {
  return (
    <li className="min-w-0 rounded-md border p-3 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="font-medium capitalize">{env.name}</h3>
        <Badge variant={healthVariant[env.health] ?? 'outline'}>
          <span className="sr-only">Health: </span>
          {env.health === 'Unknown' ? 'No data' : env.health}
        </Badge>
      </div>
      <dl className="mt-2 grid grid-cols-2 gap-x-4 gap-y-2">
        <div className="min-w-0">
          <dt className="text-xs text-muted-foreground">Version</dt>
          <dd className="font-mono [overflow-wrap:anywhere]">{env.currentVersion ?? 'Not deployed'}</dd>
        </div>
        <div className="min-w-0">
          <dt className="text-xs text-muted-foreground">Commit</dt>
          <dd className="font-mono [overflow-wrap:anywhere]">{env.currentCommitSha ?? 'None'}</dd>
        </div>
        <div className="col-span-2 min-w-0">
          <dt className="text-xs text-muted-foreground">Last deployed</dt>
          <dd>{env.lastDeployedAt ? formatDateTime(env.lastDeployedAt) : 'Never'}</dd>
        </div>
      </dl>
      <p className="mt-2 text-xs text-muted-foreground">
        {env.requiresApproval ? 'Deploys need a reviewer in GitHub.' : 'Deploys without a reviewer.'}
      </p>
    </li>
  )
}
