import { fireEvent, render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { AuthContext, type AuthContextValue } from '@/auth/auth-context'
import { approver, viewer } from '@/mocks/fixtures'
import { PALETTE_STORAGE_KEY } from '@/theme/theme-context'
import { ThemeProvider } from '@/theme/ThemeProvider'
import type { User } from '@/api/generated/model/user.zod'
import { preloadScreen } from '@/app/screens'
import Sidebar from './Sidebar'
import { SidebarProvider } from './SidebarProvider'

vi.mock('@/app/screens', () => ({ preloadScreen: vi.fn() }))

function renderSidebar(user: User = approver, signOut = vi.fn()) {
  const auth: AuthContextValue = { session: null, user, endReason: null, signIn: vi.fn(), signOut }
  render(
    <ThemeProvider now={() => new Date(2026, 11, 15, 10, 0)}>
      <AuthContext.Provider value={auth}>
        <MemoryRouter initialEntries={['/overview']}>
          <SidebarProvider>
            <Sidebar />
            <input aria-label="Search" />
            <p>Page content</p>
          </SidebarProvider>
        </MemoryRouter>
      </AuthContext.Provider>
    </ThemeProvider>,
  )
  return { signOut }
}

const sidebar = () => screen.getByRole('complementary', { name: 'Primary' })
const expanded = () => sidebar().getAttribute('data-expanded')
const openAccountMenu = () =>
  fireEvent.keyDown(screen.getByRole('button', { name: /^Account menu/ }), { key: 'Enter' })

beforeEach(() => {
  localStorage.clear()
  document.documentElement.classList.remove('dark')
  // A developer's .env.local must not decide whether mock-only links show.
  vi.stubEnv('VITE_ENABLE_MSW', '')
})

afterEach(() => {
  vi.unstubAllEnvs()
})

describe('Sidebar', () => {
  it('collapses when the pointer moves off it', () => {
    renderSidebar()
    fireEvent.mouseEnter(sidebar())
    expect(expanded()).toBe('true')
    fireEvent.mouseLeave(sidebar())
    expect(expanded()).toBe('false')
  })

  it('stays open while the pointer is in the account menu', async () => {
    renderSidebar()
    const aside = sidebar()
    fireEvent.mouseEnter(aside)
    openAccountMenu()
    await screen.findByRole('menuitem', { name: 'Sign out' })
    // The open menu hides the page from role queries, so keep the element from before.
    fireEvent.mouseLeave(aside)
    expect(aside).toHaveAttribute('data-expanded', 'true')
  })

  it('loads the code of a screen when its link is pointed at or focused', async () => {
    renderSidebar()
    fireEvent.pointerEnter(screen.getByRole('link', { name: 'Deployments' }))
    expect(preloadScreen).toHaveBeenLastCalledWith('/deployments')
    fireEvent.focus(screen.getByRole('link', { name: 'History' }))
    expect(preloadScreen).toHaveBeenLastCalledWith('/history')
  })

  it('closes after a tab is chosen and stays closed until the pointer leaves', () => {
    renderSidebar()
    fireEvent.mouseEnter(sidebar())
    expect(expanded()).toBe('true')

    const history = screen.getByRole('link', { name: 'History' })
    fireEvent.focus(history)
    fireEvent.click(history)
    expect(expanded()).toBe('false')
    expect(screen.getByRole('link', { current: 'page' })).toHaveTextContent('History')

    // Still over the rail and the link still has focus: no re-expansion.
    fireEvent.focus(history)
    fireEvent.mouseEnter(sidebar())
    expect(expanded()).toBe('false')

    fireEvent.mouseLeave(sidebar())
    fireEvent.mouseEnter(sidebar())
    expect(expanded()).toBe('true')
  })

  it('also closes when the current tab is clicked again', () => {
    renderSidebar()
    fireEvent.mouseEnter(sidebar())
    fireEvent.click(screen.getByRole('link', { name: 'Overview' }))
    expect(expanded()).toBe('false')
  })

  it('starts as a rail with every link and the profile still named', () => {
    renderSidebar()
    expect(expanded()).toBe('false')
    expect(screen.getAllByRole('link')).toHaveLength(5)
    expect(screen.getByRole('link', { current: 'page' })).toHaveTextContent('Overview')
    // Named by its content, so the visible name and role are in the accessible name (WCAG 2.5.3).
    expect(screen.getByRole('button', { name: `Account menu, ${approver.name} ${approver.role}` })).toBeInTheDocument()
  })

  it.each([
    ['real backend', ''],
    ['mock data', 'true'],
  ])('links Remediation to the latest fix with a %s', (_mode, msw) => {
    vi.stubEnv('VITE_ENABLE_MSW', msw)
    renderSidebar()
    expect(screen.getByRole('link', { name: 'Remediation' })).toHaveAttribute('href', '/remediations')
  })

  it('expands on hover and closes on a click elsewhere', () => {
    renderSidebar()
    fireEvent.mouseEnter(sidebar())
    expect(expanded()).toBe('true')

    // Clicking inside keeps it open.
    fireEvent.pointerDown(screen.getByRole('link', { name: 'History' }))
    expect(expanded()).toBe('true')

    fireEvent.pointerDown(screen.getByText('Page content'))
    expect(expanded()).toBe('false')
  })

  it('closes with Esc and toggles with Ctrl+B, but not while typing', () => {
    renderSidebar()
    fireEvent.keyDown(window, { key: 'b', ctrlKey: true })
    expect(expanded()).toBe('true')
    fireEvent.keyDown(window, { key: 'Escape' })
    expect(expanded()).toBe('false')

    fireEvent.keyDown(screen.getByLabelText('Search'), { key: 'b', ctrlKey: true })
    fireEvent.keyDown(window, { key: 'b', ctrlKey: true, shiftKey: true })
    expect(expanded()).toBe('false')
  })
})

describe('Account menu', () => {
  it('shows the role, email and a note on what the role allows', async () => {
    renderSidebar(viewer)
    openAccountMenu()
    const menu = await screen.findByRole('menu')
    expect(menu).toHaveTextContent(viewer.email)
    expect(menu).toHaveTextContent('Viewer')
    expect(menu).toHaveTextContent('Read-only access')
  })

  it('links an Approver to Users and Settings, and everyone to Change password', async () => {
    renderSidebar(approver)
    openAccountMenu()
    expect(await screen.findByRole('menuitem', { name: 'Users' })).toHaveAttribute('href', '/users')
    expect(screen.getByRole('menuitem', { name: 'Settings' })).toHaveAttribute('href', '/settings')
    expect(screen.getByRole('menuitem', { name: 'Change password' })).toHaveAttribute('href', '/account/password')
  })

  it('does not offer Users or Settings to a Viewer', async () => {
    renderSidebar(viewer)
    openAccountMenu()
    expect(await screen.findByRole('menuitem', { name: 'Change password' })).toBeInTheDocument()
    expect(screen.queryByRole('menuitem', { name: 'Users' })).not.toBeInTheDocument()
    expect(screen.queryByRole('menuitem', { name: 'Settings' })).not.toBeInTheDocument()
  })

  it('links Investigation to the latest incident, not a fixed one', () => {
    renderSidebar()
    expect(screen.getByRole('link', { name: 'Investigation' })).toHaveAttribute('href', '/incidents')
  })

  it('switches dark mode and palette without closing', async () => {
    renderSidebar()
    openAccountMenu()

    fireEvent.click(await screen.findByRole('menuitem', { name: /Dark mode/ }))
    expect(document.documentElement).toHaveClass('dark')

    fireEvent.click(screen.getByRole('menuitem', { name: 'Neon palette' }))
    expect(localStorage.getItem(PALETTE_STORAGE_KEY)).toBe('neon')
    expect(screen.getByRole('menuitem', { name: 'Neon palette' })).toHaveAttribute('aria-current', 'true')
    expect(screen.getByRole('menu')).toBeInTheDocument()
  })

  it('signs out from the menu', async () => {
    const { signOut } = renderSidebar()
    openAccountMenu()
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Sign out' }))
    expect(signOut).toHaveBeenCalledOnce()
  })
})
