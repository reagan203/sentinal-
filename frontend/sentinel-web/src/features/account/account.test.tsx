import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { MemoryRouter } from 'react-router'
import type { User } from '@/api/generated/model'
import { AuthProvider } from '@/auth/AuthProvider'
import { SESSION_STORAGE_KEY, sessionStore } from '@/auth/session-store'
import { approver, loginResponseFor, registerMockUser, viewer } from '@/mocks/fixtures'
import { server } from '@/mocks/server'
import PasswordPage from './PasswordPage'
import UsersPage from './UsersPage'

const api = (path: string) => `*/api/v1${path}`

function renderAs(user: User, page: React.ReactNode) {
  sessionStorage.setItem(SESSION_STORAGE_KEY, JSON.stringify(loginResponseFor(user)))
  sessionStore.reload()
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(
    <QueryClientProvider client={queryClient}>
      <AuthProvider>
        <MemoryRouter>{page}</MemoryRouter>
      </AuthProvider>
    </QueryClientProvider>,
  )
}

const row = async (name: string) => (await screen.findByRole('rowheader', { name: new RegExp(`^${name}`) })).closest('tr')!

describe('Users page', () => {
  it('lists everyone with their role; your own role cannot be changed here', async () => {
    renderAs(approver, <UsersPage />)
    expect(await row(viewer.name)).toHaveTextContent(`${viewer.email}Viewer`)
    const mine = await row(approver.name)
    expect(mine).toHaveTextContent('(you)')
    expect(within(mine).queryByRole('button')).not.toBeInTheDocument()
  })

  it('makes a Viewer an Approver and shows the new role', async () => {
    renderAs(approver, <UsersPage />)
    fireEvent.click(within(await row(viewer.name)).getByRole('button', { name: `Make Approver: ${viewer.name}` }))
    expect(await screen.findByRole('status')).toHaveTextContent(`${viewer.name} is now an Approver.`)
    expect(
      await within(await row(viewer.name)).findByRole('button', { name: `Make Viewer: ${viewer.name}` }),
    ).toBeInTheDocument()
  })

  it('explains a 409 in the words of the server', async () => {
    server.use(
      http.patch(api('/users/:id'), () =>
        HttpResponse.json(
          { title: 'Conflict', status: 409, detail: 'You are no longer an Approver.' },
          { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    )
    renderAs(approver, <UsersPage />)
    fireEvent.click(within(await row(viewer.name)).getByRole('button'))
    expect(await screen.findByRole('alert')).toHaveTextContent('You are no longer an Approver.')
  })

  it('pages through a long list', async () => {
    for (let i = 10; i < 35; i++) registerMockUser(`User ${i}`, `user${i}@acme.test`)
    renderAs(approver, <UsersPage />)
    expect(await screen.findByText('Page 1 of 2')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }))
    expect(await screen.findByText('Page 2 of 2')).toBeInTheDocument()
    expect(await row(viewer.name)).toBeInTheDocument()
  })

  it('asks for nothing and says why when a Viewer opens it', () => {
    let calls = 0
    server.use(
      http.get(api('/users'), () => {
        calls++
        return HttpResponse.json({}, { status: 403 })
      }),
    )
    renderAs(viewer, <UsersPage />)
    expect(screen.getByRole('heading', { name: 'Approvers only' })).toBeInTheDocument()
    expect(calls).toBe(0)
  })
})

describe('Change password page', () => {
  const type = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })
  const submit = () => fireEvent.click(screen.getByRole('button', { name: 'Change password' }))
  const fill = (current: string, next: string, confirm = next) => {
    type('Current password', current)
    type('New password', next)
    type('Confirm new password', confirm)
  }

  it('changes the password, says so and clears the form', async () => {
    let sent: unknown
    server.use(
      http.post(api('/auth/password'), async ({ request }) => {
        sent = await request.json()
        return new HttpResponse(null, { status: 204 })
      }),
    )
    renderAs(viewer, <PasswordPage />)
    fill('old-password', 'new-password')
    submit()
    expect(await screen.findByRole('status')).toHaveTextContent('Password changed.')
    expect(sent).toEqual({ currentPassword: 'old-password', newPassword: 'new-password' })
    expect(screen.getByLabelText('Current password')).toHaveValue('')
    expect(screen.getByLabelText('New password')).toHaveValue('')
  })

  it('checks every field before sending anything', () => {
    renderAs(viewer, <PasswordPage />)
    fill('', 'short', 'other')
    submit()
    expect(screen.getByText('Enter your current password.')).toBeInTheDocument()
    expect(screen.getByText('Use at least 8 characters.')).toBeInTheDocument()
    expect(screen.getByText('The passwords do not match.')).toBeInTheDocument()
    fill('same-password', 'same-password')
    submit()
    expect(screen.getByText('Choose a password you are not using now.')).toBeInTheDocument()
  })

  it('shows a wrong current password on its field, without ending the session', async () => {
    renderAs(viewer, <PasswordPage />)
    fill('wrong', 'new-password')
    submit()
    expect(await screen.findByText('The current password is wrong.')).toBeInTheDocument()
    expect(screen.getByLabelText('Current password')).toHaveAttribute('aria-invalid', 'true')
    await waitFor(() => expect(sessionStore.getSession()).not.toBeNull())
  })
})
