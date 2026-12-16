import { QueryClient } from '@tanstack/react-query'
import { ApiError } from '@/api/http'

/**
 * Builds the app's TanStack Query client with Sentinel-appropriate defaults (UI-03.1).
 *
 * - staleTime 30s: dashboards read often; live updates arrive over SignalR later (UI-03.3),
 *   so background refetch churn is unnecessary here.
 * - No refetch on window focus: an SRE console should not refire every query on tab switches.
 * - Retry policy: never retry a 4xx (auth, permission, validation, not-found, conflict,
 *   rate-limit are not transient); retry other failures (network, 5xx) a couple of times.
 */
export function createQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: 30_000,
        refetchOnWindowFocus: false,
        retry: (failureCount, error) => {
          if (error instanceof ApiError && error.status >= 400 && error.status < 500) {
            return false
          }
          return failureCount < 2
        },
      },
      mutations: {
        retry: false,
      },
    },
  })
}
