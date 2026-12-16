import { isSectionActive, navItems } from './navigation'

describe('navigation', () => {
  it('matches a section for the exact path and nested paths only', () => {
    expect(isSectionActive('/incidents', '/incidents')).toBe(true)
    expect(isSectionActive('/incidents/INC-1042', '/incidents')).toBe(true)
    expect(isSectionActive('/incidentsX', '/incidents')).toBe(false)
    expect(isSectionActive('/overview', '/incidents')).toBe(false)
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
  })
})

describe('remediation link', () => {
  it('opens the latest fix instead of a fixed id, so it works against a real backend too', () => {
    expect(navItems.find((item) => item.label === 'Remediation')?.to).toBe('/remediations')
  })
})
