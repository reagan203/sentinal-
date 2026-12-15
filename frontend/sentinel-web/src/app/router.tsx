import { lazy, Suspense, type ReactNode } from 'react'
import { Navigate, Route, Routes } from 'react-router'
import AppLayout from './AppLayout'
import { RequireAuth } from '../auth/guards'

// Each screen is its own chunk, so the first load carries only the shell and the screen opened.
const LoginPage = lazy(() => import('../features/auth/LoginPage'))
const OverviewPage = lazy(() => import('../features/overview/OverviewPage'))
const InvestigationPage = lazy(() => import('../features/investigation/InvestigationPage'))
const RemediationPage = lazy(() => import('../features/remediation/RemediationPage'))
const LatestRemediationPage = lazy(() => import('../features/remediation/LatestRemediationPage'))
const DeploymentsPage = lazy(() => import('../features/deployments/DeploymentsPage'))
const HistoryPage = lazy(() => import('../features/history/HistoryPage'))
const NotFoundPage = lazy(() => import('../features/NotFoundPage'))

/** Shown while a screen's code downloads; announced politely to screen readers. */
function ScreenLoading() {
  return (
    <div role="status" className="p-6 text-sm text-muted-foreground">
      Loading the page…
    </div>
  )
}

const screen = (element: ReactNode) => <Suspense fallback={<ScreenLoading />}>{element}</Suspense>

export default function AppRoutes() {
  return (
    <Routes>
      {/* Standalone, outside the dashboard shell. */}
      <Route path="/login" element={screen(<LoginPage />)} />

      {/* Dashboard shell with persistent sidebar + top bar; signed-in users only (UI-06). */}
      <Route element={<RequireAuth />}>
        <Route element={<AppLayout />}>
          <Route index element={<Navigate to="/overview" replace />} />
          <Route path="overview" element={screen(<OverviewPage />)} />
          <Route path="incidents/:incidentId" element={screen(<InvestigationPage />)} />
          <Route path="remediations" element={screen(<LatestRemediationPage />)} />
          <Route path="remediations/:remediationId" element={screen(<RemediationPage />)} />
          <Route path="deployments" element={screen(<DeploymentsPage />)} />
          <Route path="history" element={screen(<HistoryPage />)} />
          <Route path="*" element={screen(<NotFoundPage />)} />
        </Route>
      </Route>
    </Routes>
  )
}
