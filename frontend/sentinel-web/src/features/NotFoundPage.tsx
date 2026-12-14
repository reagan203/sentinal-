import { Link } from 'react-router'
import PageHeader from '../components/PageHeader'
import { Button } from '@/components/ui/button'

export default function NotFoundPage() {
  return (
    <section>
      <PageHeader
        title="Page not found"
        description="The page you were looking for does not exist or has moved."
      />
      <Button asChild variant="outline">
        <Link to="/overview">Back to Overview</Link>
      </Button>
    </section>
  )
}
