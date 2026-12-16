import { expect, test } from '@playwright/test'
import { incidentState, openProposedFix, raiseIncident, SERVICE_ID, signIn, signInAs, signOut, WAIT, waitForState } from './live-support'

/**
 * Live user flows against the real stack. Each test is one demo variation; test.step names are the
 * script a presenter would follow, and show up in the HTML report next to the video.
 *
 * LIVE_VARIANT=regression switches to the staging-regression flow (the backend must run with the
 * failing verifier, see README.md), and LIVE_VARIANT=failed-deployment to the one where GitHub fails the
 * first deployment; the other flows assume the default backend.
 */
const variant = process.env.LIVE_VARIANT
const regression = variant === 'regression'
const failedDeployment = variant === 'failed-deployment'

test.describe('Sentinel live flows', () => {
  test('1. Happy path: Sentinel finds the bug, the approver approves, the fix ships and recovery is verified', async ({
    page,
    request,
  }) => {
    test.skip(Boolean(variant), 'Runs with the default backend only.')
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
    test.skip(Boolean(variant), 'Runs with the default backend only.')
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
      // StagingRegression moves on to Escalated in the same save, so it is rarely seen from outside.
      await waitForState(request, key, ['StagingRegression', 'RollingBack', 'RolledBack', 'Escalated'], WAIT.resolved)
      await page.getByRole('link', { name: 'Deployments' }).click()
      await expect(page.getByRole('heading', { level: 1, name: 'Deployments' })).toBeVisible()
    })

    await test.step('If Sentinel proposes a rollback, the approver approves it', async () => {
      const rollBack = page.getByRole('button', { name: 'Roll back' })
      if (await rollBack.waitFor({ timeout: 15_000 }).then(() => true, () => false)) {
        await rollBack.click()
        await page.getByRole('dialog').getByRole('button', { name: 'Approve rollback' }).click()
      }
      await waitForState(request, key, ['RolledBack', 'StagingRegression', 'Escalated'], WAIT.resolved)
    })

    await test.step('A person has looked at it: the approver closes the escalated incident', async () => {
      if ((await waitForState(request, key, ['RolledBack', 'StagingRegression', 'Escalated'], WAIT.resolved)) !== 'Escalated') return
      await page.goto(`/incidents/${key}`)
      await page.getByRole('button', { name: 'Close incident' }).click()
      await page.getByRole('dialog').getByRole('button', { name: 'Close incident' }).click()
      await waitForState(request, key, ['Closed'], WAIT.approval)
    })
  })

  test('8. Failed deployment: the incident goes to a person, and a re-run in GitHub carries on', async ({
    page,
    request,
  }) => {
    test.skip(!failedDeployment, 'Set LIVE_VARIANT=failed-deployment and run the worker with that variation (README.md).')
    let key = ''

    await test.step('An incident opens, Sentinel proposes a fix and the approver approves it', async () => {
      key = await raiseIncident(request, 'Payments error rate spike (failed deployment demo)')
      await signIn(page, 'approver')
      await openProposedFix(page, key)
      await waitForState(request, key, ['AwaitingApproval'], WAIT.approval)
      await page.reload()
      await page.getByRole('button', { name: 'Approve', exact: true }).click()
    })

    await test.step('The staging deployment fails: the incident says so and can be closed', async () => {
      await waitForState(request, key, ['Escalated'], WAIT.resolved)
      await page.goto(`/incidents/${key}`)
      await expect(page.getByText(/The staging deployment failed/).first()).toBeVisible()
      await expect(page.getByRole('button', { name: 'Close incident' })).toBeVisible()
    })

    await test.step('Someone re-runs it in GitHub: the fix ships and recovery is verified', async () => {
      // waitForState gives up on Escalated, which is where this incident still is.
      await expect.poll(() => incidentState(request, key), { timeout: WAIT.resolved, intervals: [5_000] }).not.toBe('Escalated')
      await expect(page.getByText(/The staging deployment failed/).and(page.getByRole('alert'))).toHaveCount(0)
      await waitForState(request, key, ['Resolved'], WAIT.resolved)
    })
  })

  test('5. Accounts: someone signs up, changes their password and is made an Approver', async ({ page }) => {
    test.skip(Boolean(variant), 'Runs with the default backend only.')
    const name = `Live Newcomer ${Date.now()}`
    const email = `live.${Date.now()}@acme.test`
    const first = crypto.randomUUID()
    const second = crypto.randomUUID()
    const accountMenu = () => page.getByRole('button', { name: /^Account menu/ })

    await test.step('A new person signs up and starts as a Viewer', async () => {
      await page.goto('/signup')
      await page.getByLabel('Full name').fill(name)
      await page.getByLabel('Email').fill(email)
      await page.getByLabel('Password', { exact: true }).fill(first)
      await page.getByLabel('Confirm password').fill(first)
      await page.getByRole('button', { name: 'Create account' }).click()
      await expect(page.getByRole('heading', { level: 1, name: 'Overview' })).toBeVisible()
      await expect(accountMenu()).toHaveAccessibleName(new RegExp(`${name} Viewer`))
    })

    await test.step('They change their password and sign in with the new one', async () => {
      await accountMenu().click()
      await page.getByRole('menuitem', { name: 'Change password' }).click()
      await page.getByLabel('Current password').fill(first)
      await page.getByLabel('New password', { exact: true }).fill(second)
      await page.getByLabel('Confirm new password').fill(second)
      await page.getByRole('button', { name: 'Change password' }).click()
      await expect(page.getByText('Password changed.')).toBeVisible()
      await signOut(page)
      await signInAs(page, email, second)
      await signOut(page)
    })

    await test.step('An approver gives them the Approver role', async () => {
      await signIn(page, 'approver')
      await accountMenu().click()
      await page.getByRole('menuitem', { name: 'Users' }).click()
      await page.getByRole('button', { name: `Make Approver: ${name}` }).click()
      await expect(page.getByText(`${name} is now an Approver.`)).toBeVisible()
      await signOut(page)
    })

    await test.step('They sign in with the new role', async () => {
      await signInAs(page, email, second)
      await expect(accountMenu()).toHaveAccessibleName(new RegExp(`${name} Approver`))
    })
  })

  test('6. By hand: the approver changes an alert rule, reports an incident and proposes a rollback', async ({
    page,
    request,
  }) => {
    test.skip(Boolean(variant), 'Runs with the default backend only.')
    const title = `Refunds are slow ${Date.now()}`

    await test.step('Alert rules: the error rate limit is changed, and changed back', async () => {
      await signIn(page, 'approver')
      await page.goto(`/alert-rules?service=${SERVICE_ID}`)
      const rule = page.getByRole('form', { name: 'Error rate' })
      const limit = rule.getByLabel('Limit (%)')
      const before = await limit.inputValue()
      const other = before === '15' ? '20' : '15'
      for (const value of [other, before]) {
        await limit.fill(value)
        await rule.getByRole('button', { name: 'Save' }).click()
        await expect(rule.getByText('Saved.')).toBeVisible()
        await page.reload()
        await expect(limit).toHaveValue(value)
      }
    })

    await test.step('Overview: an incident is reported and its investigation started', async () => {
      await page.goto('/overview')
      await page.getByRole('button', { name: 'Report an incident' }).click()
      const dialog = page.getByRole('dialog', { name: 'Report an incident' })
      // Only shown when there are several services; the others may have no production to ship a fix to.
      const service = dialog.getByLabel('Service')
      if (await service.isVisible()) await service.selectOption('payments-api')
      await dialog.getByLabel('What is wrong').fill(title)
      await dialog.getByLabel('Severity').selectOption('High')
      await dialog.getByRole('button', { name: 'Report incident' }).click()
      await expect(page.getByRole('heading', { level: 2, name: new RegExp(title) })).toBeVisible()
      await page.getByRole('button', { name: 'Start investigation' }).click()
    })

    await test.step('Its fix ships, so the version before it can be rolled back to', async () => {
      const key = new URL(page.url()).pathname.split('/').at(-1)!
      await openProposedFix(page, key)
      await waitForState(request, key, ['AwaitingApproval'], WAIT.approval)
      await page.reload()
      await page.getByRole('button', { name: 'Approve', exact: true }).click()
      await waitForState(request, key, ['Resolved'], WAIT.resolved)
    })

    await test.step('Deployments: a rollback is proposed and waits for approval', async () => {
      await page.goto(`/deployments?service=${SERVICE_ID}`)
      await page.getByRole('button', { name: 'Propose a rollback' }).click()
      const dialog = page.getByRole('dialog', { name: 'Propose a rollback' })
      await dialog.getByLabel('Reason').fill('Errors rose after the last release.')
      await dialog.getByRole('button', { name: 'Propose rollback' }).click()
      await expect(page.getByText(/^Sentinel proposed a rollback/)).toBeVisible()
    })

    await test.step('The approver approves it and Sentinel starts the rollback workflow', async () => {
      await page.getByRole('button', { name: 'Roll back', exact: true }).click()
      await page.getByRole('dialog').getByRole('button', { name: 'Approve rollback' }).click()
      await expect(page.getByText(/^The rollback workflow is running|^The rollback has been deployed/)).toBeVisible({
        timeout: WAIT.approval,
      })
    })
  })

  test('7. Set up: an approver adds and turns off a user, edits a service and dismisses a false alarm', async ({
    page,
    browser,
  }) => {
    const stamp = Date.now()
    const [name, email] = [`Nia ${stamp}`, `nia.${stamp}@acme.test`]
    const theirs = await (await browser.newContext()).newPage()

    await test.step('Users: an account is created with a temporary password', async () => {
      await signIn(page, 'approver')
      await page.goto('/users')
      await page.getByRole('button', { name: 'Add a user' }).click()
      const dialog = page.getByRole('dialog', { name: 'Add a user' })
      await dialog.getByLabel('Name').fill(name)
      await dialog.getByLabel('Email').fill(email)
      await dialog.getByRole('button', { name: 'Add user' }).click()
      await expect(page.getByText(/^Temporary password for/)).toBeVisible()
    })

    await test.step('Its owner must choose their own password first', async () => {
      const temporary = await page.getByRole('status').locator('p.font-mono').innerText()
      await signInAs(theirs, email, temporary)
      await expect(theirs.getByText(/^You signed in with a temporary password/)).toBeVisible()
      await theirs.getByLabel('Current password').fill(temporary)
      await theirs.getByLabel('New password', { exact: true }).fill(`own-${stamp}`)
      await theirs.getByLabel('Confirm new password').fill(`own-${stamp}`)
      await theirs.getByRole('button', { name: 'Change password' }).click()
      await expect(theirs.getByRole('heading', { level: 1, name: 'Overview' })).toBeVisible()
    })

    await test.step('Turning the account off ends the session and blocks signing in', async () => {
      await page.reload()
      // The list is sorted by name and paged.
      const off = page.getByRole('button', { name: `Turn off: ${name}` })
      const next = page.getByRole('button', { name: 'Next page' })
      await expect(page.getByRole('table')).toBeVisible()
      while (!(await off.isVisible()) && (await next.isVisible()) && (await next.isEnabled())) {
        await next.click()
        await page.waitForLoadState('networkidle')
      }
      await off.click()
      await expect(page.getByText(`${name} can no longer sign in`)).toBeVisible()
      await theirs.goto('/history')
      await expect(theirs.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()
      await theirs.getByLabel('Email').fill(email)
      await theirs.getByLabel('Password', { exact: true }).fill(`own-${stamp}`)
      await theirs.getByRole('button', { name: 'Sign in' }).click()
      await expect(theirs.getByRole('alert')).toContainText('turned off')
      await theirs.context().close()
    })

    await test.step('Services: the language is changed and changed back, and a repository connected and removed', async () => {
      await page.goto('/services')
      for (const language of ['C# 14', 'C#']) {
        await page.getByRole('button', { name: 'Edit: payments-api' }).click()
        const dialog = page.getByRole('dialog', { name: 'Edit payments-api' })
        await dialog.getByLabel('Language').fill(language)
        await dialog.getByRole('button', { name: 'Save' }).click()
        await expect(page.getByText(language, { exact: true })).toBeVisible()
      }
      const repository = `acme/live-${stamp}`
      await page.getByRole('button', { name: 'Connect repository: Acme Payments' }).click()
      const connect = page.getByRole('dialog')
      await connect.getByLabel('Owner').fill('acme')
      await connect.getByLabel('Repository name').fill(`live-${stamp}`)
      await connect.getByRole('button', { name: 'Connect' }).click()
      await page.getByRole('button', { name: `Disconnect: ${repository}` }).click()
      await page.getByRole('dialog').getByRole('button', { name: 'Disconnect' }).click()
      await expect(page.getByRole('button', { name: `Disconnect: ${repository}` })).toHaveCount(0)
    })

    await test.step('A false alarm is closed without an investigation, and History finds it', async () => {
      const title = `False alarm ${stamp}`
      await page.goto('/overview')
      await page.getByRole('button', { name: 'Report an incident' }).click()
      const report = page.getByRole('dialog', { name: 'Report an incident' })
      await report.getByLabel('What is wrong').fill(title)
      await report.getByRole('button', { name: 'Report incident' }).click()
      await page.getByRole('button', { name: 'Close incident' }).click()
      const close = page.getByRole('dialog', { name: 'Close this incident' })
      await close.getByLabel('Reason (optional)').fill('A planned load test.')
      await close.getByRole('button', { name: 'Close incident' }).click()
      await expect(close).toBeHidden()
      await page.goto('/overview')
      await page.getByRole('link', { name: 'Open resolved or closed' }).click()
      await expect(page.getByRole('combobox', { name: 'Status' }).locator('option:checked')).toHaveText('Resolved or closed')
      await expect(page.getByRole('table')).toContainText(title)
    })
  })
})
