import { useId } from 'react'
import type { Deployment } from '@/api/generated/model'
import { Badge } from '@/components/ui/badge'
import { formatDateTime } from '@/lib/format'
import { newestFirst } from './deployment-order'

const statusVariant: Record<Deployment['status'], 'healthy' | 'critical' | 'secondary'> = {
  Succeeded: 'healthy',
  Failed: 'critical',
  InProgress: 'secondary',
}
const statusText: Record<Deployment['status'], string> = {
  Succeeded: 'Succeeded',
  Failed: 'Failed',
  InProgress: 'In progress',
}

export default function HistoryTable({ deployments, serviceName }: { deployments: Deployment[]; serviceName: string }) {
  const headingId = useId()
  if (deployments.length === 0) {
    return <p className="text-sm text-muted-foreground">No deployments recorded for {serviceName}.</p>
  }
  const rows = [...deployments].sort(newestFirst)
  return (
    <div tabIndex={0} role="group" aria-labelledby={headingId} className="overflow-x-auto rounded-md focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring">
      <table className="w-full min-w-[40rem] text-left text-sm">
        <caption id={headingId} className="sr-only">
          Deployments of {serviceName}, newest first
        </caption>
        <thead>
          <tr className="text-xs text-muted-foreground">
            {['Version', 'Environment', 'Type', 'Status', 'Commit', 'Started', 'Finished'].map((h) => (
              <th key={h} scope="col" className="py-1.5 pr-3 font-medium">
                {h}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((d) => (
            <tr key={d.id} className="border-t">
              <th scope="row" className="py-2 pr-3 font-mono font-medium">
                {d.version}
              </th>
              <td className="py-2 pr-3 capitalize">{d.environment}</td>
              <td className="py-2 pr-3">{d.type}</td>
              <td className="py-2 pr-3">
                <Badge variant={statusVariant[d.status]}>{statusText[d.status]}</Badge>
              </td>
              <td className="py-2 pr-3 font-mono">{d.commitSha}</td>
              <td className="py-2 pr-3 whitespace-nowrap">{formatDateTime(d.startedAt)}</td>
              <td className="py-2 whitespace-nowrap">{d.finishedAt ? formatDateTime(d.finishedAt) : 'Running'}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
