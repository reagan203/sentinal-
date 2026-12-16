import { expect, test, type APIRequestContext, type Page } from '@playwright/test'

/** The Sentinel API. Override with SENTINEL_API_URL. */
export const API = (process.env.SENTINEL_API_URL ?? 'http://localhost:8080/api/v1').replace(/\/+$/, '')

/** The seeded payments-api service (DemoSeeder). Override with SENTINEL_SERVICE_ID. */
export const SERVICE_ID = process.env.SENTINEL_SERVICE_ID ?? '5e6d0a2b-0000-4000-8000-000000000101'

export const USERS = { approver: 'approver@acme.test', viewer: 'viewer@acme.test' } as const
export type Role = keyof typeof USERS

/** The seeded users' password. Read from the environment only; never written to a file. */
export function seedPassword(): string {
  const password = process.env.SENTINEL_SEED_PASSWORD
  if (!password) {
    throw new Error(
      'Set SENTINEL_SEED_PASSWORD first (the value in the repo root .env). See e2e/live/README.md, step 3.',
    )
  }
  return password
}

/** How long each stage may take. The real LLM needs a few seconds per agent; the pipeline about 90 s. */
export const WAIT = {
  fix: 5 * 60_000,
  approval: 5 * 60_000,
  resolved: 6 * 60_000,
} as const

/** Lifecycle states that end an incident's run (for waits that should not hang forever). */
export const TERMINAL = ['Resolved', 'Closed', 'Rejected', 'RolledBack', 'Escalated', 'NeedsHumanInvestigation'] as const

/** A bearer token for API calls made by the test itself (creating incidents, reading state). */
export async function apiToken(request: APIRequestContext, role: Role = 'approver'): Promise<string> {
  const response = await request.post(`${API}/auth/login`, { data: { email: USERS[role], password: seedPassword() } })
  expect(response.ok(), `login as ${role} failed: ${response.status()}`).toBeTruthy()
  return ((await response.json()) as { accessToken: string }).accessToken
}

/**
 * What the detector would do on a real error spike: opens an incident on payments-api and starts
 * the investigation. Telemetry is simulated in this setup, so the test raises it by hand.
 */
export async function raiseIncident(request: APIRequestContext, title: string): Promise<string> {
  const headers = { Authorization: `Bearer ${await apiToken(request)}` }
  const created = await request.post(`${API}/incidents`, {
    headers,
    data: { serviceId: SERVICE_ID, title, severity: 'High' },
  })
  expect(created.status(), await created.text()).toBe(201)
  const { key } = (await created.json()) as { key: string }
  const started = await request.post(`${API}/incidents/${key}/investigate`, { headers })
  expect(started.status(), await started.text()).toBe(202)
  test.info().annotations.push({ type: 'incident', description: key })
  return key
}

export async function incidentState(request: APIRequestContext, key: string): Promise<string> {
  const response = await request.get(`${API}/incidents/${key}`, {
    headers: { Authorization: `Bearer ${await apiToken(request)}` },
  })
  expect(response.ok()).toBeTruthy()
  return ((await response.json()) as { state: string }).state
}

/** Waits until the incident is in one of `states`; fails early if it ends somewhere else. */
export async function waitForState(
  request: APIRequestContext,
  key: string,
  states: readonly string[],
  timeout: number,
): Promise<string> {
  let last = ''
  await expect
    .poll(
      async () => {
        last = await incidentState(request, key)
        if (!states.includes(last) && (TERMINAL as readonly string[]).includes(last)) {
          throw new Error(`${key} ended in ${last}, expected ${states.join(' or ')}`)
        }
        return states.includes(last)
      },
      { timeout, intervals: [2_000, 5_000], message: `${key} to reach ${states.join(' or ')}` },
    )
    .toBe(true)
  return last
}

/** Signs in through the Login screen as a seeded user. */
export const signIn = (page: Page, role: Role) => signInAs(page, USERS[role], seedPassword())

export async function signInAs(page: Page, email: string, password: string) {
  await page.goto('/login')
  await page.getByLabel('Email').fill(email)
  // exact: the field's show/hide button is labelled "Show password".
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  // Not a fixed screen: signing in returns to the page that was open at sign-out.
  await expect(page.getByRole('button', { name: /^Account menu/ })).toBeVisible()
}

export async function signOut(page: Page) {
  await page.getByRole('button', { name: /^Account menu/ }).click()
  await page.getByRole('menuitem', { name: 'Sign out' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible()
}

/** Opens the incident's Investigation screen and waits for Gemini's fix, then follows the button. */
export async function openProposedFix(page: Page, key: string) {
  await page.goto(`/incidents/${key}`)
  await expect(page.getByRole('heading', { level: 2, name: new RegExp(`^${key}:`) })).toBeVisible()
  const viewFix = page.getByRole('link', { name: 'View proposed fix' })
  await expect(viewFix).toBeVisible({ timeout: WAIT.fix })
  await viewFix.click()
  await expect(page.getByRole('heading', { level: 1, name: 'Remediation' })).toBeVisible()
}
