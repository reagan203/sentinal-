import { useQuery } from '@tanstack/react-query'
import { Link, Navigate } from 'react-router'
import { Card } from '@/components/ui/card'
import { screens } from '@/lib/precinct'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import { findLatestIncident } from './latest'

/**
 * The sidebar's Investigation link (/incidents). Incident keys are only known at run time, so this
 * finds the latest incident and replaces itself with its page; with no incident yet it says so.
 */
export default function LatestIncidentPage() {
  const latest = useQuery({
    queryKey: ['incidents', 'latest'],
    queryFn: ({ signal }) => findLatestIncident(signal),
    // Every visit looks again: an incident may have been opened since the last one.
    staleTime: 0,
    gcTime: 0,
  })

  if (latest.data) return <Navigate to={`/incidents/${latest.data.key}`} replace />

  return (
    <section>
      <PageHeader title={screens.investigation.title} />
      <QueryPanel name="the latest incident" query={latest}>
        {() => (
          <Card className="p-6">
            <h2 className="text-lg font-semibold">No incidents yet</h2>
            <p className="mt-1 text-sm text-muted-foreground">
              Sentinel opens an incident when a detection rule trips. It will open here once there is one.
            </p>
            <Link to="/overview" className="mt-3 inline-block text-sm underline underline-offset-4">
              Back to overview
            </Link>
          </Card>
        )}
      </QueryPanel>
    </section>
  )
}
