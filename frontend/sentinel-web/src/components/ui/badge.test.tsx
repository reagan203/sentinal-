import { render, screen } from '@testing-library/react'
import { Badge } from './badge'

describe('Badge', () => {
  // axe color-contrast (UI-09 browser check): day-shift amber #b45309 on a 10% amber tint is 4.39:1,
  // under the 4.5:1 AA minimum for 12 px text. The 5% tint measures about 4.7:1 on the white card.
  it('keeps the degraded tint light enough for AA text contrast', () => {
    render(<Badge variant="degraded">Waiting for approval</Badge>)
    const badge = screen.getByText('Waiting for approval')
    expect(badge.className).toContain('bg-status-degraded/5')
    expect(badge.className).not.toMatch(/bg-status-degraded\/(?:[1-9]\d)\b/)
  })
})
