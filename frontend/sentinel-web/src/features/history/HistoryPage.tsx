import PageHeader from '../../components/PageHeader'
import PlaceholderPanel from '../../components/PlaceholderPanel'

export default function HistoryPage() {
  return (
    <section>
      <PageHeader
        title="History"
        description="Resolved incidents with filtering, search and downloadable incident reports."
      />
      <PlaceholderPanel>
        The incident list, filters and report viewer will render here (UI-10).
      </PlaceholderPanel>
    </section>
  )
}
