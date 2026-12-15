import type { ReactNode } from 'react'
import { ApiError } from '@/api/http'
import { Button } from '@/components/ui/button'

interface QueryPanelProps<T> {
  /** What is being loaded, e.g. "incidents". */
  name: string
  query: { data: T | undefined; error?: unknown; isError: boolean; isFetching: boolean; refetch: () => unknown }
  children: (data: T) => ReactNode
}

/** The API's own explanation (ProblemDetails detail, else title), when it sent one. */
function problemText(error: unknown): string | undefined {
  if (!(error instanceof ApiError)) return undefined
  const text = error.problem?.detail ?? error.problem?.title
  return text?.trim() || undefined
}

/** Loading and error states for one query. Data already loaded stays visible if a refresh fails. */
export default function QueryPanel<T>({ name, query, children }: QueryPanelProps<T>) {
  const { data, error, isError, isFetching, refetch } = query
  const reason = problemText(error)

  if (data === undefined && !isError) {
    return (
      <div role="status">
        <span className="text-sm text-muted-foreground">Loading {name}…</span>
        <div className="mt-3 h-16 animate-pulse rounded-md bg-muted motion-reduce:animate-none" aria-hidden="true" />
      </div>
    )
  }
  return (
    <>
      {isError ? (
        <div role="alert" className="mb-4 flex flex-wrap items-center gap-3 text-sm">
          <p>
            {data === undefined
              ? `Could not load ${name}.`
              : `Could not refresh ${name}. Showing the last known data.`}
            {reason ? <span className="block text-muted-foreground">{reason}</span> : null}
          </p>
          <Button variant="outline" size="sm" disabled={isFetching} onClick={() => void refetch()}>
            Retry
          </Button>
        </div>
      ) : null}
      {data === undefined ? null : children(data)}
    </>
  )
}
