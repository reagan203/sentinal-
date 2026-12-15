import { screens } from '@/lib/precinct'
import PageHeader from '../../components/PageHeader'
import PlaceholderPanel from '../../components/PlaceholderPanel'

export default function HistoryPage() {
  return (
    <section>
      <PageHeader
        title={screens.history.title}
      />
      <PlaceholderPanel>
        The incident list, filters and report viewer will render here (UI-10).
      </PlaceholderPanel>
    </section>
  )
}
