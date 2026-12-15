import { activeSection, isSectionActive, navItems, visibleNavItems } from './navigation'

describe('navigation', () => {
  it('matches a section for the exact path and nested paths only', () => {
    expect(isSectionActive('/incidents', '/incidents')).toBe(true)
    expect(isSectionActive('/incidents/INC-1042', '/incidents')).toBe(true)
    expect(isSectionActive('/incidentsX', '/incidents')).toBe(false)
    expect(isSectionActive('/overview', '/incidents')).toBe(false)
  })

  it('resolves the active nav item from the current path', () => {
    expect(activeSection('/deployments')?.label).toBe('Deployments')
    expect(activeSection('/remediations/REM-9')?.label).toBe('Remediation')
    expect(activeSection('/login')).toBeUndefined()
  })

  it('exposes exactly one entry per primary screen', () => {
    expect(navItems.map((item) => item.label)).toEqual([
      'Overview',
      'Investigation',
      'Remediation',
      'Deployments',
      'History',
    ])
  })
})

describe('visibleNavItems', () => {
  it('lists every section with mock data', () => {
    expect(visibleNavItems(true)).toEqual(navItems)
  })

  it('drops the fixture-only remediation link against a real backend', () => {
    expect(visibleNavItems(false).map((item) => item.label)).toEqual(['Overview', 'Investigation', 'Deployments', 'History'])
  })

  it('still knows the remediation section for the top bar in real mode', () => {
    expect(activeSection('/remediations/abc')?.label).toBe('Remediation')
  })
})
