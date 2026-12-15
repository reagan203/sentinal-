import { render, screen } from '@testing-library/react'
import { Button } from './button'

describe('Button', () => {
  // axe color-contrast (UI-10 browser check): in the night theme a 90% primary under the light
  // label measured 4.48:1 on hover, under the 4.5:1 AA minimum.
  it('keeps the full primary colour on hover in the night theme', () => {
    render(<Button>Download .md</Button>)
    const button = screen.getByRole('button', { name: 'Download .md' })
    expect(button.className).toContain('dark:hover:bg-primary ')
    expect(button.className).not.toMatch(/dark:hover:bg-primary\/\d+/)
  })
})
