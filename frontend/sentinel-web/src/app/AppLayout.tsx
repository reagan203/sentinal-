import { Outlet, useLocation } from 'react-router'
import Sidebar from '../components/layout/Sidebar'
import { SidebarProvider } from '../components/layout/SidebarProvider'
import TopBar from '../components/layout/TopBar'

export default function AppLayout() {
  const { pathname } = useLocation()

  return (
    <SidebarProvider>
      <div className="flex min-h-screen bg-background text-foreground">
        <a
          href="#main-content"
          className="sr-only focus:not-sr-only focus:absolute focus:left-4 focus:top-4 focus:z-50 focus:rounded-md focus:bg-primary focus:px-3 focus:py-2 focus:text-primary-foreground"
        >
          Skip to content
        </a>
        <Sidebar />
        <div className="flex min-w-0 flex-1 flex-col">
          <TopBar />
          <main id="main-content" tabIndex={-1} className="flex-1 p-6">
            {/* Keyed by path so the short entrance plays once per navigation, not on data updates. */}
            <div key={pathname} className="page-enter">
              <Outlet />
            </div>
          </main>
        </div>
      </div>
    </SidebarProvider>
  )
}
