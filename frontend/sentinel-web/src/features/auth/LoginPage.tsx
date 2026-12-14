import { Link } from 'react-router'
import { Button } from '@/components/ui/button'
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/card'

export default function LoginPage() {
  return (
    <main className="flex min-h-screen items-center justify-center bg-background p-6 text-foreground">
      <Card className="w-full max-w-sm">
        <CardHeader>
          <div className="mb-2 flex items-center gap-2">
            <span className="size-2.5 rounded-full bg-status-healthy" aria-hidden="true" />
            <span className="text-sm font-semibold tracking-wide">Sentinel</span>
          </div>
          <CardTitle className="text-xl">Sign in</CardTitle>
          <CardDescription>
            Authentication and role-aware access will be implemented here (UI-06).
          </CardDescription>
        </CardHeader>
        <CardContent>
          <Button asChild className="w-full">
            <Link to="/overview">Continue to Overview</Link>
          </Button>
        </CardContent>
      </Card>
    </main>
  )
}
