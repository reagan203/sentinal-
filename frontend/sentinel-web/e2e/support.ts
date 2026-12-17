import { expect, type Page } from '@playwright/test'

export const WIDTHS = [375, 1440] as const
export type Theme = 'light' | 'dark'
export const THEMES: readonly Theme[] = ['light', 'dark']

/**
 * The fixed clock. The theme follows the clock (day shift 07:00-18:59), so the time of day is the
 * theme: 10:00 UTC is the day shift (light), 22:00 UTC the night watch (dark). The date is the
 * INC-1042 fixture's day.
 */
const CLOCK: Record<Theme, string> = {
  light: '2026-11-28T10:00:00Z',
  dark: '2026-11-28T22:00:00Z',
}

/** INC-1042 has 64 events; 64 is the resolved end state. */
const REPLAY_DONE = 64
/** Event 36 is ApprovalRequired: the fix waits for a decision, so Approve and Reject are live. */
const AWAITING_APPROVAL = 36

export const REMEDIATION_PATH = '/remediations/00000300-0000-4000-8000-000000000300'

export async function prepare(page: Page, width: number, theme: Theme) {
  await page.setViewportSize({ width, height: 900 })
  // Date is fixed; timers run normally, so React, MSW and axe are unaffected.
  await page.clock.setFixedTime(new Date(CLOCK[theme]))
}

/** Signs in through the Login screen (mocks accept any password) and lands on `path`. */
export async function signIn(page: Page, path: string) {
  await page.goto(path)
  const form = page.getByRole('button', { name: 'Sign in' })
  const main = page.getByRole('heading', { level: 1 }).first()
  await expect(form.or(main).first()).toBeVisible()
  if (!(await form.isVisible())) return
  await page.getByLabel('Email').fill('approver@acme.test')
  // exact: the field's show/hide button is labelled "Show password".
  await page.getByLabel('Password', { exact: true }).fill('e2e-password')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('heading', { level: 1 }).first()).toBeVisible()
}

/**
 * The e2e build's fake stream replays INC-1042 up to this sequence at once and stops there
 * (E2E_REPLAY_UNTIL_KEY in src/realtime/app-incident-stream.ts). Call before the screen loads.
 */
async function replayUntil(page: Page, sequence: number) {
  await page.addInitScript((until) => sessionStorage.setItem('sentinel.e2e.replayUntil', String(until)), sequence)
  // The incident's REST state must agree with the replay point (src/mocks/browser.ts).
  if (sequence === AWAITING_APPROVAL) {
    await page.addInitScript(() => sessionStorage.setItem('sentinel.e2e.awaitingApproval', 'on'))
  }
}

/** Waits until the replayed events have been applied and every request has settled. */
export async function settled(page: Page) {
  // The fake stream applies the replayed events in the same tick as its timeline read.
  await page.waitForLoadState('networkidle')
}

/**
 * Opens a dialog the way a keyboard user does. A pointer click waits for animation frames, which
 * the installed clock owns, so it would stall; focus and Enter need no frames.
 *
 * The trigger is visible before the incident state arrives but stays disabled until then, and a
 * re-render can drop focus, so a single Enter can be lost on a slow runner: wait until it is
 * enabled, then press again until the dialog is open.
 */
async function openFromKeyboard(page: Page, button: string, dialog: string) {
  const trigger = page.getByRole('button', { name: button, exact: true })
  const opened = page.getByRole('dialog', { name: dialog })
  await expect(trigger).toBeEnabled()
  await expect(async () => {
    if (!(await opened.isVisible())) {
      await trigger.focus()
      await page.keyboard.press('Enter')
    }
    await expect(opened).toBeVisible({ timeout: 2_000 })
  }).toPass({ timeout: 10_000 })
}

export interface ScreenState {
  name: string
  /** Opens the screen (and any dialog) after signing in. */
  open: (page: Page) => Promise<void>
}

const heading = (page: Page, name: string) => expect(page.getByRole('heading', { level: 1, name })).toBeVisible()

/** The five SRS screens plus the account, service and alert rule screens, every dialog, and the report viewer. */
export const STATES: ScreenState[] = [
  {
    name: 'login',
    open: async (page) => {
      await page.goto('/login')
      await expect(page.getByRole('button', { name: 'Sign in' })).toBeVisible()
    },
  },
  {
    name: 'signup',
    open: async (page) => {
      await page.goto('/signup')
      await expect(page.getByRole('button', { name: 'Create account' })).toBeVisible()
    },
  },
  {
    name: 'users',
    open: async (page) => {
      await signIn(page, '/users')
      await settled(page)
      await heading(page, 'Users')
      await expect(page.getByRole('table')).toBeVisible()
    },
  },
  {
    name: 'users-add-dialog',
    open: async (page) => {
      await signIn(page, '/users')
      await settled(page)
      await heading(page, 'Users')
      await openFromKeyboard(page, 'Add a user', 'Add a user')
    },
  },
  {
    name: 'users-temporary-password',
    open: async (page) => {
      await signIn(page, '/users')
      await settled(page)
      const reset = 'Reset the password of Victor Viewer'
      await openFromKeyboard(page, 'Reset password: Victor Viewer', reset)
      await page.getByRole('dialog', { name: reset }).getByRole('button', { name: 'Reset password' }).focus()
      await page.keyboard.press('Enter')
      await expect(page.getByText('mock-temporary-password')).toBeVisible()
      await expect(page.getByRole('dialog')).toHaveCount(0)
    },
  },
  {
    name: 'settings',
    open: async (page) => {
      await signIn(page, '/settings')
      await settled(page)
      await heading(page, 'Settings')
      await expect(page.getByRole('form', { name: 'AI model' })).toBeVisible()
    },
  },
  {
    name: 'services',
    open: async (page) => {
      await signIn(page, '/services')
      await settled(page)
      await heading(page, 'Services')
      await expect(page.getByRole('heading', { level: 3, name: 'payments-api' })).toBeVisible()
    },
  },
  {
    name: 'services-edit-dialog',
    open: async (page) => {
      await signIn(page, '/services')
      await settled(page)
      await heading(page, 'Services')
      await openFromKeyboard(page, 'Edit: payments-api', 'Edit payments-api')
    },
  },
  {
    name: 'services-fix-settings-dialog',
    open: async (page) => {
      await signIn(page, '/services')
      await settled(page)
      await heading(page, 'Services')
      await openFromKeyboard(page, 'Fix settings: payments-api', 'Fix settings of payments-api')
    },
  },
  {
    name: 'services-connect-dialog',
    open: async (page) => {
      await signIn(page, '/services')
      await settled(page)
      await heading(page, 'Services')
      await openFromKeyboard(page, 'Connect repository: Acme Payments', 'Connect a repository to Acme Payments')
    },
  },
  {
    name: 'change-password',
    open: async (page) => {
      await signIn(page, '/account/password')
      await settled(page)
      await heading(page, 'Change password')
    },
  },
  {
    name: 'overview',
    open: async (page) => {
      await replayUntil(page, REPLAY_DONE)
      await signIn(page, '/overview')
      await settled(page)
      await heading(page, 'Overview')
      await expect(page.getByTestId('error-rate-series')).toBeVisible()
      // Overview applies the replay through list refetches, so wait for the end state itself.
      await expect(page.getByRole('list', { name: 'Recent cases' })).toContainText('Resolved')
      await expect(page.getByRole('list', { name: 'Cases by status' })).toHaveText(/^Resolved\s*1$/)
      await page.waitForLoadState('networkidle')
    },
  },
  {
    name: 'overview-report-dialog',
    open: async (page) => {
      await replayUntil(page, REPLAY_DONE)
      await signIn(page, '/overview')
      await settled(page)
      await openFromKeyboard(page, 'Report an incident', 'Report an incident')
    },
  },
  {
    name: 'alert-rules',
    open: async (page) => {
      await signIn(page, '/alert-rules')
      await settled(page)
      await heading(page, 'Alert rules')
      await expect(page.getByRole('form', { name: 'Error rate' })).toBeVisible()
    },
  },
  {
    name: 'investigation',
    open: async (page) => {
      await replayUntil(page, REPLAY_DONE)
      await signIn(page, '/incidents/INC-1042')
      await settled(page)
      await heading(page, 'Investigation')
      await expect(page.getByRole('list', { name: 'Incident timeline' })).toBeVisible()
    },
  },
  {
    name: 'remediation',
    open: async (page) => {
      await replayUntil(page, AWAITING_APPROVAL)
      await signIn(page, REMEDIATION_PATH)
      await settled(page)
      await heading(page, 'Remediation')
      await expect(page.getByRole('button', { name: 'Reject' })).toBeVisible()
    },
  },
  {
    name: 'remediation-reject-dialog',
    open: async (page) => {
      await replayUntil(page, AWAITING_APPROVAL)
      await signIn(page, REMEDIATION_PATH)
      await settled(page)
      await openFromKeyboard(page, 'Reject', 'Reject this fix')
      await expect(page.getByRole('dialog', { name: 'Reject this fix' })).toBeVisible()
    },
  },
  {
    name: 'deployments',
    open: async (page) => {
      await replayUntil(page, REPLAY_DONE)
      await signIn(page, '/deployments')
      await settled(page)
      await heading(page, 'Deployments')
    },
  },
  {
    name: 'deployments-propose-dialog',
    open: async (page) => {
      await replayUntil(page, REPLAY_DONE)
      await signIn(page, '/deployments')
      await settled(page)
      await openFromKeyboard(page, 'Propose a rollback', 'Propose a rollback')
    },
  },
  {
    name: 'deployments-rollback-dialog',
    open: async (page) => {
      // Read by installE2eScenarios (src/mocks/browser.ts) when the e2e build starts.
      await page.addInitScript(() => sessionStorage.setItem('sentinel.e2e.proposeRollback', 'on'))
      await replayUntil(page, REPLAY_DONE)
      await signIn(page, '/deployments')
      await settled(page)
      await openFromKeyboard(page, 'Roll back', 'Approve this rollback')
      await expect(page.getByRole('dialog', { name: 'Approve this rollback' })).toBeVisible()
    },
  },
  {
    name: 'deployments-reject-rollback-dialog',
    open: async (page) => {
      await page.addInitScript(() => sessionStorage.setItem('sentinel.e2e.proposeRollback', 'on'))
      await replayUntil(page, REPLAY_DONE)
      await signIn(page, '/deployments')
      await settled(page)
      await openFromKeyboard(page, 'Reject rollback', 'Reject this rollback')
    },
  },
  {
    name: 'history',
    open: async (page) => {
      await signIn(page, '/history')
      await heading(page, 'History')
      await expect(page.getByRole('table')).toBeVisible()
    },
  },
  {
    name: 'history-report',
    open: async (page) => {
      await signIn(page, '/history?report=INC-1042')
      await expect(page.getByRole('region', { name: 'Report for INC-1042' }).getByRole('heading', { level: 3 }).first()).toBeVisible()
    },
  },
]
