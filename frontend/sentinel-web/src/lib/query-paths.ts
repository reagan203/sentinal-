import type { QueryClient } from '@tanstack/react-query'

/**
 * Reads again every cached query whose key starts with one of these. Orval's keys begin with the
 * request path, so '/incidents' covers the list and everything below each incident.
 */
export function invalidatePaths(queryClient: QueryClient, ...prefixes: readonly string[]): Promise<void> {
  return queryClient.invalidateQueries({
    predicate: ({ queryKey: [first] }) =>
      typeof first === 'string' && prefixes.some((prefix) => first.startsWith(prefix)),
  })
}
