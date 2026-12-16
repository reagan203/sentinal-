import { activeSection, isSectionActive, navItems } from './navigation'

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

describe('investigation link', () => {
  it('opens the latest incident instead of a fixed key', () => {
    expect(navItems.find((item) => item.label === 'Investigation')?.to).toBe('/incidents')
    expect(activeSection('/incidents')?.label).toBe('Investigation')
  })
})

describe('remediation link', () => {
  it('opens the latest fix instead of a fixed id, so it works against a real backend too', () => {
    expect(navItems.find((item) => item.label === 'Remediation')?.to).toBe('/remediations')
  })

  it('marks the section active on the latest-fix page and on a fix', () => {
    expect(activeSection('/remediations')?.label).toBe('Remediation')
    expect(activeSection('/remediations/abc')?.label).toBe('Remediation')
  })
})
