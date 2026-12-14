import { createQueryClient } from './query-client'
import { ApiError } from '@/api/http'

describe('createQueryClient', () => {
  it('applies Sentinel query defaults', () => {
    const defaults = createQueryClient().getDefaultOptions()

    expect(defaults.queries?.staleTime).toBe(30_000)
    expect(defaults.queries?.refetchOnWindowFocus).toBe(false)
    expect(defaults.mutations?.retry).toBe(false)
  })

  describe('retry policy', () => {
    const retry = createQueryClient().getDefaultOptions().queries?.retry as (
      failureCount: number,
      error: unknown,
    ) => boolean

    it('never retries a 4xx ApiError', () => {
      expect(retry(0, new ApiError('Not Found', 404, undefined))).toBe(false)
      expect(retry(0, new ApiError('Conflict', 409, undefined))).toBe(false)
    })

    it('retries a 5xx ApiError until the cap', () => {
      const serverError = new ApiError('Boom', 500, undefined)
      expect(retry(0, serverError)).toBe(true)
      expect(retry(1, serverError)).toBe(true)
      expect(retry(2, serverError)).toBe(false)
    })

    it('retries a non-ApiError (network) failure until the cap', () => {
      const networkError = new Error('Failed to fetch')
      expect(retry(0, networkError)).toBe(true)
      expect(retry(2, networkError)).toBe(false)
    })
  })
})
