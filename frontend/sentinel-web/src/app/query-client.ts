import { QueryClient } from '@tanstack/react-query'
import { ApiError } from '@/api/http'
import { STALE_AFTER_MS } from '@/lib/refresh'

/** How often a read that failed for a passing reason (network, 5xx) is tried again. */
const MAX_RETRIES = 2

/**
 * Builds the app's TanStack Query client with Sentinel-appropriate defaults (UI-03.1).
 *
 * - Data stays fresh for a while: live updates arrive over SignalR, so every screen change does
 *   not need to read everything again.
 * - No refetch on window focus: an SRE console should not refire every query on tab switches.
 * - Retry policy: never retry a 4xx (auth, permission, validation, not-found, conflict,
 *   rate-limit are not transient); retry other failures (network, 5xx) a couple of times.
 */
export function createQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: STALE_AFTER_MS,
        refetchOnWindowFocus: false,
        retry: (failureCount, error) =>
          !(error instanceof ApiError && error.isClientError) && failureCount < MAX_RETRIES,
      },
      mutations: {
        retry: false,
      },
    },
  })
}
