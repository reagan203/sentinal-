import { http, HttpResponse } from 'msw'
import { setupWorker } from 'msw/browser'
import type { Remediation } from '@/api/generated/model'
import { incidentDetail, matchesIncident, remediation } from './fixtures'
import { handlers } from './handlers'

/** MSW worker for local development and the Playwright build (see main.tsx). */
export const worker = setupWorker(...handlers)

/**
 * Playwright scenarios (UI-13), installed only in the e2e build. The INC-1042 fixture has no
 * proposed rollback (OPEN-QUESTIONS 10), so the Rollback dialog needs one served on request.
 */
export function installE2eScenarios(): void {
  const rollback: Remediation = {
    ...remediation,
    id: '00000300-0000-4000-8000-0000000000e2',
    kind: 'Rollback',
    status: 'Proposed',
    branchName: null,
    explanation: 'Production error rate rose after the last deploy.',
    risks: 'Returns production to the last verified version.',
    filesChanged: [],
    linesChanged: 0,
    rollback: { environment: 'production', targetVersion: '1.4.1', targetImageTag: '1.4.1-3f8a2b7', status: 'Proposed' },
  }
  // Session flags, so a scenario survives page loads (each starts a fresh worker).
  // The fixture incident is Resolved, so Approve and Reject are always blocked; this one is the
  // incident at its approval point (event 36), which the e2e replay stops at too.
  if (sessionStorage.getItem(E2E_AWAITING_APPROVAL_FLAG) === 'on') {
    worker.use(
      http.get('*/api/v1/incidents/:id', ({ params }) =>
        matchesIncident(String(params.id))
          ? HttpResponse.json({ ...incidentDetail, state: 'AwaitingApproval', resolvedAt: null })
          : undefined,
      ),
    )
  }
  if (sessionStorage.getItem(E2E_ROLLBACK_FLAG) === 'on') {
    worker.use(
      http.get('*/api/v1/incidents/:id/remediations', ({ params }) =>
        matchesIncident(String(params.id)) ? HttpResponse.json([remediation, rollback]) : HttpResponse.json([]),
      ),
    )
  }
}

/** Set to "on" in sessionStorage to serve INC-1042 as awaiting approval (e2e build only). */
export const E2E_AWAITING_APPROVAL_FLAG = 'sentinel.e2e.awaitingApproval'

/** Set to "on" in sessionStorage to serve a proposed rollback for INC-1042 (e2e build only). */
export const E2E_ROLLBACK_FLAG = 'sentinel.e2e.proposeRollback'
