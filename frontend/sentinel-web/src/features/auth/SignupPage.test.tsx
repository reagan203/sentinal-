import { fireEvent, render, screen } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { MemoryRouter, useLocation } from 'react-router'
import AppRoutes from '@/app/router'
import { QueryProvider } from '@/app/QueryProvider'
import { AuthProvider } from '@/auth/AuthProvider'
import { SESSION_STORAGE_KEY, sessionStore } from '@/auth/session-store'
import { approver } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import { ThemeProvider } from '@/theme/ThemeProvider'

const api = (path: string) => `*/api/v1${path}`

function CurrentPath() {
  return <div data-testid="path">{useLocation().pathname}</div>
}

function renderAt(path: string) {
  render(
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

const path = () => screen.getByTestId('path').textContent
const type = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })

interface SignupInput {
  name?: string
  email?: string
  password?: string
  confirm?: string
}

function fillForm({ name = 'Nia Newcomer', email = 'nia@acme.test', password = 'correct-horse', confirm }: SignupInput = {}) {
  confirm ??= password
  type('Full name', name)
  type('Email', email)
  type('Password', password)
  type('Confirm password', confirm)
}

const submit = () => fireEvent.click(screen.getByRole('button', { name: 'Create account' }))

beforeEach(() => {
  sessionStorage.clear()
  sessionStore.reload()
})

describe('sign-up page', () => {
  it('creates a Viewer account, signs it in and opens the overview', async () => {
    renderAt('/signup')
    await screen.findByRole('heading', { name: 'Create an account', level: 1 })
    fillForm()
    submit()

    expect(await screen.findByRole('button', { name: /^Account menu, Nia Newcomer/ })).toBeInTheDocument()
    expect(path()).toBe('/overview')
    const stored = JSON.parse(sessionStorage.getItem(SESSION_STORAGE_KEY)!)
    expect(stored.user).toMatchObject({ email: 'nia@acme.test', role: 'Viewer' })
  })

  it('checks every field before sending anything', async () => {
    let calls = 0
    server.use(
      http.post(api('/auth/register'), () => {
        calls++
        return HttpResponse.json({}, { status: 500 })
      }),
    )
    renderAt('/signup')
    await screen.findByRole('heading', { name: 'Create an account', level: 1 })
    fillForm({ name: ' ', email: 'not-an-email', password: 'short', confirm: 'other' })
    submit()

    expect(screen.getByText('Enter your name.')).toBeInTheDocument()
    expect(screen.getByText('Enter a valid email address.')).toBeInTheDocument()
    expect(screen.getByText('Use at least 8 characters.')).toBeInTheDocument()
    expect(screen.getByText('The passwords do not match.')).toBeInTheDocument()
    expect(screen.getByLabelText('Email')).toHaveAttribute('aria-invalid', 'true')
    expect(calls).toBe(0)
  })

  it('says so when the email already has an account, and clears the passwords', async () => {
    renderAt('/signup')
    await screen.findByRole('heading', { name: 'Create an account', level: 1 })
    fillForm({ email: approver.email })
    submit()

    expect(await screen.findByRole('alert')).toHaveTextContent('An account with this email already exists.')
    expect(screen.getByLabelText('Password')).toHaveValue('')
    expect(screen.getByLabelText('Confirm password')).toHaveValue('')
  })

  it('explains that sign-up is turned off when the server says 403', async () => {
    server.use(
      http.post(api('/auth/register'), () =>
        HttpResponse.json(
          { type: 'about:blank', title: 'Forbidden', status: 403, detail: 'Sign-up is turned off on this server. Ask an Approver for an account.' },
          { status: 403, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    )
    renderAt('/signup')
    await screen.findByRole('heading', { name: 'Create an account', level: 1 })
    fillForm()
    submit()

    expect(await screen.findByRole('alert')).toHaveTextContent('Sign-up is turned off on this server. Ask an Approver for an account.')
    expect(path()).toBe('/signup')
  })

  it('shows both passwords with one eye button', async () => {
    renderAt('/signup')
    await screen.findByRole('heading', { name: 'Create an account', level: 1 })
    const eye = screen.getByRole('button', { name: 'Show password' })
    expect(screen.getByLabelText('Password')).toHaveAttribute('type', 'password')

    fireEvent.click(eye)
    expect(screen.getByLabelText('Password')).toHaveAttribute('type', 'text')
    expect(screen.getByLabelText('Confirm password')).toHaveAttribute('type', 'text')
    expect(screen.getByRole('button', { name: 'Hide password' })).toHaveAttribute('aria-pressed', 'true')
  })

  it('links to and from the sign-in page', async () => {
    renderAt('/login')
    fireEvent.click(await screen.findByRole('link', { name: 'Create an account' }))
    expect(await screen.findByRole('heading', { name: 'Create an account', level: 1 })).toBeInTheDocument()
    fireEvent.click(screen.getByRole('link', { name: 'Sign in' }))
    expect(await screen.findByRole('heading', { name: 'Sign in', level: 1 })).toBeInTheDocument()
  })
})

describe('sign-in page', () => {
  it('shows and hides the password with the eye button', async () => {
    renderAt('/login')
    await screen.findByRole('heading', { name: 'Sign in', level: 1 })
    const input = screen.getByLabelText('Password')
    expect(input).toHaveAttribute('type', 'password')
    fireEvent.click(screen.getByRole('button', { name: 'Show password' }))
    expect(input).toHaveAttribute('type', 'text')
    fireEvent.click(screen.getByRole('button', { name: 'Hide password' }))
    expect(input).toHaveAttribute('type', 'password')
  })

  it('glows the card on hover or focus', async () => {
    renderAt('/login')
    const heading = await screen.findByRole('heading', { name: 'Sign in', level: 1 })
    expect(heading.closest('.card-glow')).not.toBeNull()
  })
})
