import { useGetDeploymentVerification } from '@/api/generated/deployments/deployments'
import type { Deployment } from '@/api/generated/model'
import { formatDateTime } from '@/lib/format'
import { REFRESH_MS } from '@/lib/refresh'
import QueryPanel from '../../components/QueryPanel'
import VerificationPanel from './VerificationPanel'

/** The latest deployment of one environment and whether the service recovered after it. */
export default function RecoveryCheck({ deployment }: { deployment: Deployment }) {
  // Pending until the post-deploy window has passed; a verdict is stored once and never changes.
  const verification = useGetDeploymentVerification(deployment.id, {
    query: { refetchInterval: ({ state }) => (state.data?.result === 'Pending' ? REFRESH_MS.moving : false) },
  })
  return (
    <div className="space-y-2">
      <p className="text-xs text-muted-foreground">
        Version <span className="font-mono">{deployment.version}</span>, deployed {formatDateTime(deployment.startedAt)}
      </p>
      <QueryPanel name={`the ${deployment.environment} verification`} query={verification}>
        {(data) => <VerificationPanel verification={data} version={deployment.version} />}
      </QueryPanel>
    </div>
  )
}
