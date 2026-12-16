import { render, screen } from '@testing-library/react'
import PlaceholderPanel from './PlaceholderPanel'

describe('PlaceholderPanel', () => {
  it('renders its message content', () => {
    render(<PlaceholderPanel>Charts and KPIs render here (UI-04).</PlaceholderPanel>)

    expect(screen.getByText('Charts and KPIs render here (UI-04).')).toBeInTheDocument()
  })
})
