import { useQuery } from '@tanstack/react-query'
import { Link, Navigate } from 'react-router'
import { Card } from '@/components/ui/card'
import { screens } from '@/lib/precinct'
import PageHeader from '../../components/PageHeader'
import QueryPanel from '../../components/QueryPanel'
import { findLatestRemediation } from './latest'

/**
 * The sidebar's Remediation link (/remediations). Remediation ids are only known at run time, so
 * this finds the latest fix and replaces itself with that fix's page; with no fix yet it says so.
 */
export default function LatestRemediationPage() {
  const latest = useQuery({
    queryKey: ['remediations', 'latest'],
    queryFn: ({ signal }) => findLatestRemediation(signal),
    // Every visit looks again: a fix may have been proposed since the last one.
    staleTime: 0,
    gcTime: 0,
  })

  if (latest.data) return <Navigate to={`/remediations/${latest.data.id}`} replace />

  return (
    <section>
      <PageHeader title={screens.remediation.title} />
      <QueryPanel name="the latest fix" query={latest}>
        {() => (
          <Card className="p-6">
            <h2 className="text-lg font-semibold">No fix proposed yet</h2>
            <p className="mt-1 text-sm text-muted-foreground">
              Sentinel proposes a fix while it investigates an incident. It will open here once there is one.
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
