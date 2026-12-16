import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { MemoryRouter, useLocation } from 'react-router'
import { getCurrentUser } from '@/api/generated/auth/auth'
import { ApiError } from '@/api/http'
import AppRoutes from '@/app/router'
import { QueryProvider } from '@/app/QueryProvider'
import { approver, loginResponseFor, registerMockUser, remediation, REMEDIATION_ID, viewer } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import type { User } from '@/api/generated/model/user.zod'
import { AuthProvider } from './AuthProvider'
import { ThemeProvider } from '@/theme/ThemeProvider'
import { returnPath } from './return-path'
import { SESSION_STORAGE_KEY, sessionStore } from './session-store'

const api = (path: string) => `*/api/v1${path}`

function problem(status: number, title: string, detail: string, extra: Record<string, unknown> = {}) {
  return HttpResponse.json(
    { type: 'about:blank', title, status, detail, ...extra },
    { status, headers: { 'Content-Type': 'application/problem+json' } },
  )
}

function CurrentPath() {
  const location = useLocation()
  return <div data-testid="path">{location.pathname}</div>
}

function renderApp(path: string) {
  return render(
    <ThemeProvider>
      <QueryProvider>
        <AuthProvider>
          <MemoryRouter initialEntries={[path]}>
            <AppRoutes />
            <CurrentPath />
          </MemoryRouter>
        </AuthProvider>
      </QueryProvider>
    </ThemeProvider>,
  )
}

function seedSession(user: User, expiresAt?: string) {
  const response = loginResponseFor(user)
  sessionStorage.setItem(
    SESSION_STORAGE_KEY,
    JSON.stringify(expiresAt ? { ...response, expiresAt } : response),
  )
  sessionStore.reload()
}

const path = () => screen.getByTestId('path').textContent
const emailInput = () => screen.getByLabelText('Email')
const passwordInput = () => screen.getByLabelText('Password')

function submitLogin(email: string, password: string) {
  fireEvent.change(emailInput(), { target: { value: email } })
  fireEvent.change(passwordInput(), { target: { value: password } })
  fireEvent.click(screen.getByRole('button', { name: 'Sign in' }))
}

async function signIn(user: User) {
  await screen.findByRole('heading', { name: 'Sign in', level: 1 })
  submitLogin(user.email, 'any-password')
  await screen.findByRole('button', { name: /^Account menu/ })
}

/** Sign out lives in the account menu at the bottom of the sidebar. */
async function signOutViaMenu() {
  fireEvent.keyDown(screen.getByRole('button', { name: /^Account menu/ }), { key: 'Enter' })
  fireEvent.click(await screen.findByRole('menuitem', { name: 'Sign out' }))
}

const decisionButtons = () =>
  screen.queryAllByRole('button', { name: /^(approve|reject|roll back)$/i })

beforeEach(() => {
  // Keep the realtime layer on its polling path, as the other screen tests do.
  vi.stubEnv('VITE_ENABLE_MSW', '')
  sessionStorage.clear()
  sessionStore.reload()
})

afterEach(() => {
  vi.unstubAllEnvs()
})

describe('route protection', () => {
  it('redirects a signed-out user to the login page', async () => {
    renderApp('/deployments')
    expect(await screen.findByRole('heading', { name: 'Sign in', level: 1 })).toBeInTheDocument()
    expect(path()).toBe('/login')
    expect(screen.queryByRole('button', { name: /^Account menu/ })).not.toBeInTheDocument()
  })

  it('returns the user to the page they asked for after signing in', async () => {
    renderApp('/remediations/rem-7')
    await signIn(approver)
    expect(path()).toBe('/remediations/rem-7')
    // Screens load lazily, so the page may still be downloading when the path changes.
    expect(await screen.findByText('rem-7')).toBeInTheDocument()
  })

  it('goes to the overview when the login page was opened directly', async () => {
    renderApp('/login')
    await signIn(viewer)
    expect(path()).toBe('/overview')
  })

  it('sends a signed-in user away from the login page without a loop', async () => {
    seedSession(viewer)
    renderApp('/login')
    await waitFor(() => expect(path()).toBe('/overview'))
    expect(screen.queryByRole('heading', { name: 'Sign in', level: 1 })).not.toBeInTheDocument()
  })

  it('keeps someone with a temporary password on the password page until they replace it', async () => {
    const user = registerMockUser('Tess Temp', 'tess@acme.test', { mustChangePassword: true })
    seedSession(user)
    renderApp('/history')
    expect(await screen.findByText(/You signed in with a temporary password/)).toBeInTheDocument()
    expect(path()).toBe('/account/password')
    const fill = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })
    fill('Current password', 'temporary-one')
    fill('New password', 'my-own-password')
    fill('Confirm new password', 'my-own-password')
    fireEvent.click(screen.getByRole('button', { name: 'Change password' }))
    await waitFor(() => expect(path()).toBe('/overview'))
    expect(sessionStore.getSession()?.user.mustChangePassword).toBe(false)
  })

  it('accepts only same-app return paths that are not the login page', () => {
    expect(returnPath({ from: { pathname: '/incidents/abc', search: '?tab=x', hash: '' } })).toBe('/incidents/abc?tab=x')
    expect(returnPath({ from: { pathname: '//evil.example/x' } })).toBe('/overview')
    expect(returnPath({ from: { pathname: 'https://evil.example' } })).toBe('/overview')
    expect(returnPath({ from: { pathname: '/login' } })).toBe('/overview')
    expect(returnPath(null)).toBe('/overview')
    expect(returnPath('garbage')).toBe('/overview')
  })
})

describe('login', () => {
  it('signs in, stores the session for this tab and sends the bearer token', async () => {
    renderApp('/deployments')
    await signIn(approver)

    expect(screen.getByText(approver.name)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /^Account menu, .+ Approver$/ })).toBeInTheDocument()
    expect(JSON.parse(sessionStorage.getItem(SESSION_STORAGE_KEY) ?? '{}').user.id).toBe(approver.id)
    await expect(getCurrentUser()).resolves.toEqual(approver)
  })

  it('UI-T20: shows field errors before calling the API', async () => {
    let calls = 0
    server.use(
      http.post(api('/auth/login'), () => {
        calls += 1
        return HttpResponse.json({})
      }),
    )
    renderApp('/login')
    await screen.findByRole('heading', { name: 'Sign in', level: 1 })

    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }))
    expect(await screen.findByText('Enter your email address.')).toBeInTheDocument()
    expect(screen.getByText('Enter your password.')).toBeInTheDocument()
    expect(emailInput()).toHaveAttribute('aria-invalid', 'true')

    submitLogin('not-an-email', 'x')
    expect(await screen.findByText('Enter a valid email address.')).toBeInTheDocument()
    expect(calls).toBe(0)
  })

  it('UI-T20: a 401 shows the invalid-credentials message and clears the password', async () => {
    renderApp('/login')
    await screen.findByRole('heading', { name: 'Sign in', level: 1 })
    submitLogin('nobody@acme.test', 'wrong')

    expect(await screen.findByRole('alert')).toHaveTextContent('Invalid email or password.')
    expect(passwordInput()).toHaveValue('')
    expect(emailInput()).toHaveValue('nobody@acme.test')
    expect(path()).toBe('/login')
    expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull()
  })

  it('UI-T20: maps 400 problem field errors onto the fields', async () => {
    server.use(
      http.post(api('/auth/login'), () =>
        problem(400, 'Validation failed', 'One or more fields are invalid.', {
          errors: { Email: ['Email is not a seeded user address.'] },
        }),
      ),
    )
    renderApp('/login')
    await screen.findByRole('heading', { name: 'Sign in', level: 1 })
    submitLogin('approver@acme.test', 'x')

    expect(await screen.findByText('Email is not a seeded user address.')).toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent('One or more fields are invalid.')
  })

  it('says when the account is turned off', async () => {
    const user = registerMockUser('Otto Off', 'otto@acme.test', { disabled: true })
    renderApp('/login')
    await screen.findByRole('heading', { name: 'Sign in', level: 1 })
    submitLogin(user.email, 'any-password')
    expect(await screen.findByRole('alert')).toHaveTextContent(/^This account is turned off\. Ask an Approver\.$/)
  })

  it('explains rate limiting and unexpected errors', async () => {
    server.use(http.post(api('/auth/login'), () => problem(429, 'Too Many Requests', 'Slow down.')))
    renderApp('/login')
    await screen.findByRole('heading', { name: 'Sign in', level: 1 })
    submitLogin('approver@acme.test', 'x')
    expect(await screen.findByRole('alert')).toHaveTextContent('Too many sign-in attempts')

    server.use(http.post(api('/auth/login'), () => problem(500, 'Server Error', 'Boom.')))
    submitLogin('approver@acme.test', 'x')
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('server error'))
    // The API's own explanation is kept (UI-T34).
    expect(screen.getByRole('alert')).toHaveTextContent('Boom.')

    server.use(http.post(api('/auth/login'), () => HttpResponse.error()))
    submitLogin('approver@acme.test', 'x')
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Could not reach the Sentinel API'))
    expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull()
  })
})

describe('logout and session expiry', () => {
  it('signs out: clears the session and token, and returns to the login page', async () => {
    renderApp('/deployments')
    await signIn(approver)

    await signOutViaMenu()

    const toast = await screen.findByText('You have signed out.')
    // A toast outside the sign-in card, not a note inside the form; it can be dismissed.
    expect(toast.closest('[role="status"]')).not.toBeNull()
    expect(toast.closest('form')).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Dismiss notification' }))
    expect(screen.queryByText('You have signed out.')).not.toBeInTheDocument()
    expect(path()).toBe('/login')
    expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull()
    const error = await getCurrentUser().catch((e: unknown) => e)
    expect(error).toBeInstanceOf(ApiError)
    expect((error as ApiError).status).toBe(401)
  })

  it('treats a missing or corrupt stored session as signed out', async () => {
    sessionStorage.setItem(SESSION_STORAGE_KEY, '{not json')
    sessionStore.reload()
    renderApp('/overview')
    expect(await screen.findByRole('heading', { name: 'Sign in', level: 1 })).toBeInTheDocument()
    expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull()
  })

  it('rejects a stored session that has already expired', async () => {
    seedSession(approver, new Date(Date.now() - 1000).toISOString())
    renderApp('/deployments')
    expect(await screen.findByRole('heading', { name: 'Sign in', level: 1 })).toBeInTheDocument()
    expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull()
  })

  it('ends the session when the token expires while the app is open', async () => {
    server.use(
      http.post(api('/auth/login'), () =>
        HttpResponse.json({ ...loginResponseFor(approver), expiresAt: new Date(Date.now() + 400).toISOString() }),
      ),
    )
    renderApp('/deployments')
    await signIn(approver)

    // The page has status regions of its own (loading, live updates), so find the notice by its text.
    const notice = await screen.findByText(/Your session has expired/, {}, { timeout: 3000 })
    expect(notice.closest('[role="status"]')).not.toBeNull()
    expect(path()).toBe('/login')
    expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull()
  })

  it('ends the session when the API answers 401 to a signed-in request', async () => {
    seedSession(viewer)
    server.use(http.get(api('/incidents/overview'), () => problem(401, 'Unauthorized', 'Token expired.')))
    renderApp('/overview')

    // The page has status regions of its own (loading, live updates), so find the notice by its text.
    const notice = await screen.findByText(/Your session has expired/, {}, { timeout: 3000 })
    expect(notice.closest('[role="status"]')).not.toBeNull()
    expect(path()).toBe('/login')
  })

  it('keeps the session across a reload of the same tab', async () => {
    seedSession(viewer)
    const first = renderApp('/deployments')
    await screen.findByRole('button', { name: /^Account menu/ })
    first.unmount()

    sessionStore.reload()
    renderApp('/deployments')
    expect(await screen.findByRole('button', { name: /^Account menu/ })).toBeInTheDocument()
  })
})

describe('role-aware UI', () => {
  /** The fixture is the happy path with no rollback; these tests need one proposed (UI-T30). */
  function rollbackProposed() {
    server.use(
      http.get(api('/incidents/:id/remediations'), () =>
        HttpResponse.json([
          remediation,
          { ...remediation, id: '0000b000-0000-4000-8000-000000000001', kind: 'Rollback', status: 'Proposed', branchName: null },
        ]),
      ),
    )
  }

  it('UI-T21: a Viewer never sees approve, reject or rollback controls', async () => {
    seedSession(viewer)
    const view = renderApp(`/remediations/${REMEDIATION_ID}`)
    await screen.findByText(/Read-only access/)
    expect(decisionButtons()).toHaveLength(0)
    view.unmount()

    rollbackProposed()
    renderApp('/deployments')
    await screen.findByText(/Read-only access/)
    expect(decisionButtons()).toHaveLength(0)
  })

  it('an Approver sees approve and reject on a remediation and rollback on deployments', async () => {
    seedSession(approver)
    const view = renderApp(`/remediations/${REMEDIATION_ID}`)
    expect(await screen.findByRole('button', { name: 'Approve' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Reject' })).toBeInTheDocument()
    expect(screen.queryByText(/Read-only access/)).not.toBeInTheDocument()
    view.unmount()

    rollbackProposed()
    renderApp('/deployments')
    expect(await screen.findByRole('button', { name: 'Roll back' })).toBeInTheDocument()
  })

  it('UI-T21: switching from Approver to Viewer removes the controls', async () => {
    renderApp(`/remediations/${REMEDIATION_ID}`)
    await signIn(approver)
    // The remediation screen loads the fix before it shows the decision controls.
    expect(await screen.findByRole('button', { name: 'Approve' })).toBeInTheDocument()

    await signOutViaMenu()
    await signIn(viewer)

    expect(screen.getByRole('button', { name: /^Account menu, .+ Viewer$/ })).toBeInTheDocument()
    expect(await screen.findByText(/Read-only access/)).toBeInTheDocument()
    expect(decisionButtons()).toHaveLength(0)
  })
})
