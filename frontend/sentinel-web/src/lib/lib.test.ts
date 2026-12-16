import { QueryClient } from '@tanstack/react-query'
import { ApiError } from '@/api/http'
import { fetchAllPages } from './all-pages'
import { describeError, fieldErrorsOf } from './api-error'
import { byDeliveryOrder, environmentLabel, environmentNames } from './environments'
import { invalidatePaths } from './query-paths'

const invalid = (errors: Record<string, string[]>) =>
  new ApiError('Bad request', 400, undefined, { title: 'Bad request', status: 400, errors })

describe('fetchAllPages', () => {
  const items = Array.from({ length: 5 }, (_, i) => ({ id: `item-${i}` }))
  const pageOf = (list: typeof items, page: number) => ({
    items: list.slice((page - 1) * 2, page * 2),
    pageSize: 2,
    total: list.length,
  })

  it('reads as many pages as the server says there are, in order', async () => {
    const read = vi.fn(async (page: number) => pageOf(items, page))
    expect(await fetchAllPages(read)).toEqual(items)
    expect(read.mock.calls.flat()).toEqual([1, 2, 3])
  })

  it('keeps one copy of an item that moved to the next page between two reads', async () => {
    const grown = [{ id: 'new' }, ...items]
    const result = await fetchAllPages(async (page) => pageOf(page === 1 ? items : grown, page))
    expect(result.map(({ id }) => id)).toEqual(['item-0', 'item-1', 'item-2', 'item-3', 'item-4'])
  })

  it('reads once when there is nothing', async () => {
    const read = vi.fn(async () => ({ items: [], pageSize: 100, total: 0 }))
    expect(await fetchAllPages(read)).toEqual([])
    expect(read).toHaveBeenCalledTimes(1)
  })
})

describe('environments', () => {
  it('come from the contract, in delivery order', () => {
    expect(environmentNames).toEqual(['staging', 'production'])
    const names = [{ name: 'qa' }, { name: 'production' }, { name: 'staging' }]
    expect(names.sort(byDeliveryOrder).map(({ name }) => name)).toEqual(['staging', 'production', 'qa'])
    expect(environmentLabel('staging')).toBe('Staging')
  })
})

describe('invalidatePaths', () => {
  it('marks only the queries below the given paths as out of date', async () => {
    const client = new QueryClient()
    const keys = [['/incidents'], ['/incidents/1/findings', { page: 1 }], ['/services/1/health'], ['overview', 'incidents'], [42]]
    for (const key of keys) client.setQueryData(key, 'cached')
    await invalidatePaths(client, '/incidents', 'overview')
    expect(keys.map((key) => client.getQueryState(key)?.isInvalidated)).toEqual([true, true, false, true, false])
  })
})

describe('API error texts', () => {
  it('maps the messages of a 400 to the form, whatever the case of the keys', () => {
    const error = invalid({ NewPassword: ['Too short.', 'Too common.'], other: ['Ignored.'] })
    expect(fieldErrorsOf(error, ['currentPassword', 'newPassword'])).toEqual({ newPassword: 'Too short. Too common.' })
    expect(fieldErrorsOf(new ApiError('Conflict', 409, undefined, error.problem), ['newPassword'])).toEqual({})
    expect(fieldErrorsOf(new Error('offline'), ['newPassword'])).toEqual({})
  })

  it('shows the server field messages, and a hint when there are none', () => {
    expect(describeError(invalid({ name: ['Name is taken.'] }), 'add the service')).toBe('Name is taken.')
    expect(describeError(new ApiError('Bad request', 400, undefined), 'add the service')).toBe(
      'Could not add the service. Check the form and try again.',
    )
  })
})
