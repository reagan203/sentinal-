import { useState, type ReactNode } from 'react'
import { QueryClientProvider } from '@tanstack/react-query'
import { createQueryClient } from './query-client'

/**
 * Provides a single, stable QueryClient to the app (UI-03.1). The client is created once per
 * mount via lazy state so React never discards it on re-render.
 */
export function QueryProvider({ children }: { children: ReactNode }) {
  const [queryClient] = useState(createQueryClient)
  return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
}
