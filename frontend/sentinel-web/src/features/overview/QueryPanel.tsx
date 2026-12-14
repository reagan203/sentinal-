import type { ReactNode } from 'react'
import { Button } from '@/components/ui/button'

interface QueryPanelProps<T> {
  /** What is being loaded, e.g. "incidents". */
  name: string
  query: { data: T | undefined; isError: boolean; isFetching: boolean; refetch: () => unknown }
  children: (data: T) => ReactNode
}

/** Loading and error states for one query. Data already loaded stays visible if a refresh fails. */
export default function QueryPanel<T>({ name, query, children }: QueryPanelProps<T>) {
  const { data, isError, isFetching, refetch } = query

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
