import PageHeader from '../../components/PageHeader'
import PlaceholderPanel from '../../components/PlaceholderPanel'

export default function OverviewPage() {
  return (
    <section>
      <PageHeader
        title="Overview"
        description="Service health, active incidents and error-rate trends across monitored environments."
      />
      <PlaceholderPanel>
        Health cards, incident counts and the error-rate chart will render here (UI-04).
      </PlaceholderPanel>
    </section>
  )
}
