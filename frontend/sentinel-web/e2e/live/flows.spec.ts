import { expect, test } from '@playwright/test'
import { openProposedFix, raiseIncident, signIn, WAIT, waitForState } from './live-support'

/**
 * Live user flows against the real stack. Each test is one demo variation; test.step names are the
 * script a presenter would follow, and show up in the HTML report next to the video.
 *
 * LIVE_VARIANT=regression switches to the staging-regression flow (the backend must run with the
 * failing verifier, see README.md); the other flows assume the default, passing verifier.
 */
const regression = process.env.LIVE_VARIANT === 'regression'

test.describe('Sentinel live flows', () => {
  test('1. Happy path: Sentinel finds the bug, the approver approves, the fix ships and recovery is verified', async ({
    page,
    request,
  }) => {
    test.skip(regression, 'Runs with the default (passing) verifier only.')
    let key = ''

    await test.step('A production symptom opens an incident (the detector, simulated here)', async () => {
      key = await raiseIncident(request, 'Payments error rate spike after v1.4.2')
    })

    await test.step('The approver signs in and sees the open incident on Overview', async () => {
      await signIn(page, 'approver')
      await expect(page.getByText(key).first()).toBeVisible({ timeout: 30_000 })
    })

    await test.step('Investigation: the agents collect evidence and propose a fix', async () => {
      await openProposedFix(page, key)
    })

    await test.step('Remediation: the fix passed the sandbox and waits for a decision', async () => {
      await waitForState(request, key, ['AwaitingApproval'], WAIT.approval)
      await page.reload()
      await expect(page.getByRole('button', { name: 'Approve', exact: true })).toBeEnabled()
    })

    await test.step('The approver approves the fix', async () => {
      await page.getByRole('button', { name: 'Approve', exact: true }).click()
      await expect(page.getByText('Decision recorded:')).toBeVisible()
    })

    await test.step('Deployments: CI, staging, the recovery check and production run', async () => {
      await page.getByRole('link', { name: 'Deployments' }).click()
      await expect(page.getByRole('heading', { level: 1, name: 'Deployments' })).toBeVisible()
      await waitForState(request, key, ['Resolved'], WAIT.resolved)
      await page.reload()
    })

    await test.step('History: the incident is closed as resolved', async () => {
      await page.getByRole('link', { name: 'History' }).click()
      await expect(page.getByRole('link', { name: key }).first()).toBeVisible()
    })
  })

  test('2. Reject: the approver turns the fix down with a reason', async ({ page, request }) => {
    test.skip(regression, 'Runs with the default (passing) verifier only.')
    let key = ''

    await test.step('An incident opens and Sentinel proposes a fix', async () => {
      key = await raiseIncident(request, 'Payments latency spike (reject demo)')
      await signIn(page, 'approver')
      await openProposedFix(page, key)
      await waitForState(request, key, ['AwaitingApproval'], WAIT.approval)
      await page.reload()
    })

    await test.step('The approver rejects it and says why', async () => {
      await page.getByRole('button', { name: 'Reject', exact: true }).click()
      await page.getByLabel('Reason for rejecting').fill('The fix hides the leak instead of disposing the connection.')
      await page.getByRole('button', { name: 'Reject fix' }).click()
      await expect(page.getByText('Rejection recorded.')).toBeVisible()
    })

    await test.step('Nothing ships: the fix is marked rejected and can no longer be approved', async () => {
      await expect(page.getByText('Decision recorded:')).toBeVisible()
      await expect(page.getByText('Rejected', { exact: true }).first()).toBeVisible()
      await expect(page.getByRole('button', { name: 'Approve', exact: true })).toHaveCount(0)
    })
  })

  test('3. Viewer: sees everything, can decide nothing', async ({ page, request }) => {
    let key = ''

    await test.step('An incident opens and its fix waits for approval', async () => {
      key = await raiseIncident(request, 'Payments pool exhaustion (viewer demo)')
      await waitForState(request, key, ['AwaitingApproval'], WAIT.approval)
    })

    await test.step('The viewer signs in and follows the incident to its fix', async () => {
      await signIn(page, 'viewer')
      await openProposedFix(page, key)
    })

    await test.step('The decision is read-only for a viewer', async () => {
      await expect(page.getByText('Read-only access. Approving and rejecting a fix need the Approver role.')).toBeVisible()
      await expect(page.getByRole('button', { name: 'Approve', exact: true })).toHaveCount(0)
      await expect(page.getByRole('button', { name: 'Reject', exact: true })).toHaveCount(0)
    })
  })

  test('4. Staging regression: the fix fails the recovery check and Sentinel rolls back', async ({ page, request }) => {
    test.skip(!regression, 'Set LIVE_VARIANT=regression and run the backend with the failing verifier (README.md).')
    let key = ''

    await test.step('An incident opens, Sentinel proposes a fix and the approver approves it', async () => {
      key = await raiseIncident(request, 'Payments error rate spike (regression demo)')
      await signIn(page, 'approver')
      await openProposedFix(page, key)
      await waitForState(request, key, ['AwaitingApproval'], WAIT.approval)
      await page.reload()
      await page.getByRole('button', { name: 'Approve', exact: true }).click()
    })

    await test.step('Staging fails the recovery check: the pipeline stops before production', async () => {
      await waitForState(request, key, ['StagingRegression', 'RollingBack', 'RolledBack'], WAIT.resolved)
      await page.getByRole('link', { name: 'Deployments' }).click()
      await expect(page.getByRole('heading', { level: 1, name: 'Deployments' })).toBeVisible()
    })

    await test.step('If Sentinel proposes a rollback, the approver approves it', async () => {
      const approveRollback = page.getByRole('button', { name: 'Approve rollback' })
      if (await approveRollback.first().isVisible({ timeout: 30_000 }).catch(() => false)) {
        await approveRollback.first().click()
        await page.getByRole('dialog').getByRole('button', { name: 'Approve rollback' }).click()
      }
      await waitForState(request, key, ['RolledBack', 'StagingRegression', 'Escalated'], WAIT.resolved)
    })
  })
})
