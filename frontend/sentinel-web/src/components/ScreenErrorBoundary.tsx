import { Component, type ErrorInfo, type ReactNode } from 'react'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'

/**
 * Keeps the shell usable when a screen cannot be shown. The usual cause is a new release: the old
 * screen files are gone from the server, and a reload gets the new ones.
 */
export class ScreenErrorBoundary extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false }

  static getDerivedStateFromError() {
    return { failed: true }
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error('[ScreenErrorBoundary]', error.message, info.componentStack)
  }

  render() {
    if (!this.state.failed) return this.props.children
    return (
      <Card tone="none" role="alert" className="mx-auto max-w-xl p-6">
        <h1 className="text-lg font-semibold">This page could not be shown</h1>
        <p className="mt-1 text-sm text-muted-foreground">
          Sentinel may have been updated since you opened it, or the connection dropped. Reload to try again.
        </p>
        <Button size="sm" className="mt-4" onClick={() => window.location.reload()}>
          Reload
        </Button>
      </Card>
    )
  }
}
