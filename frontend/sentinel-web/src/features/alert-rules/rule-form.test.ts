import { detectionRules } from '@/mocks/fixtures'
import { readForm, toForm } from './rule-form'

const [errorRate, latency, pool] = detectionRules

describe('rule form', () => {
  it('shows shares as percentages and saves them as ratios', () => {
    expect(toForm(errorRate)).toEqual({ threshold: '10', minRequests: '100', windows: '2', enabled: true })
    expect(toForm({ ...errorRate, threshold: 0.07 }).threshold).toBe('7')
    expect(readForm('ErrorRate', { ...toForm(errorRate), threshold: '7' }).request).toEqual({
      threshold: 0.07,
      minRequests: 100,
      windows: 2,
      enabled: true,
    })
  })

  it('keeps response times in milliseconds', () => {
    expect(toForm(latency).threshold).toBe('2000')
    expect(readForm('LatencyP95', { ...toForm(latency), threshold: '1500.5' }).request?.threshold).toBe(1500.5)
  })

  it('reads a pool limit that was stored as a percentage', () => {
    expect(toForm({ ...pool, threshold: 90 }).threshold).toBe('90')
    expect(readForm('PoolUsage', toForm({ ...pool, threshold: 90 })).request?.threshold).toBe(0.9)
  })

  it.each([
    ['threshold', ''],
    ['threshold', '0'],
    ['threshold', '100'],
    ['threshold', 'ten'],
    ['minRequests', '-1'],
    ['minRequests', '1.5'],
    ['minRequests', ''],
    ['minRequests', '3000000000'],
    ['windows', '0'],
    ['windows', '11'],
  ] as const)('refuses %s = "%s"', (field, value) => {
    const result = readForm('ErrorRate', { ...toForm(errorRate), [field]: value })
    expect(result.request).toBeUndefined()
    expect(result.errors?.[field]).toBeTruthy()
  })
})
