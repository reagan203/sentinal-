import { render, screen } from '@testing-library/react'
import { evidence, findings } from '@/mocks/fixtures'
import FindingsPanel from './FindingsPanel'

it('shows no score or bar for a finding without a confidence', () => {
  render(
    <FindingsPanel
      findings={[{ ...findings[0], confidence: null }]}
      evidence={evidence}
      selectedEvidenceId={null}
      onSelectEvidence={() => {}}
    />,
  )
  expect(screen.getByText('Confidence not available')).toBeInTheDocument()
  expect(screen.queryByRole('meter')).not.toBeInTheDocument()
  expect(screen.queryByText(/%/, { selector: 'span' })).not.toBeInTheDocument()
})

it('shows what would disprove a hypothesis when the API provides it', () => {
  render(
    <FindingsPanel
      findings={[{ ...findings[0], disproof: 'Pool usage stays < 50% while errors persist' }]}
      evidence={evidence}
      selectedEvidenceId={null}
      onSelectEvidence={() => {}}
    />,
  )
  expect(
    screen.getByText('Would be disproved if: Pool usage stays < 50% while errors persist'),
  ).toBeInTheDocument()
})
