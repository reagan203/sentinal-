import { lazy, Suspense, type ReactNode } from 'react'
import { Navigate, Route, Routes } from 'react-router'
import AppLayout from './AppLayout'
import { RequireAuth } from '../auth/guards'

// Each screen is its own chunk, so the first load carries only the shell and the screen opened.
const LoginPage = lazy(() => import('../features/auth/LoginPage'))
const SignupPage = lazy(() => import('../features/auth/SignupPage'))
const OverviewPage = lazy(() => import('../features/overview/OverviewPage'))
const LatestIncidentPage = lazy(() => import('../features/investigation/LatestIncidentPage'))
const InvestigationPage = lazy(() => import('../features/investigation/InvestigationPage'))
const RemediationPage = lazy(() => import('../features/remediation/RemediationPage'))
const LatestRemediationPage = lazy(() => import('../features/remediation/LatestRemediationPage'))
const DeploymentsPage = lazy(() => import('../features/deployments/DeploymentsPage'))
const HistoryPage = lazy(() => import('../features/history/HistoryPage'))
const AlertRulesPage = lazy(() => import('../features/alert-rules/AlertRulesPage'))
const ServicesPage = lazy(() => import('../features/services/ServicesPage'))
const UsersPage = lazy(() => import('../features/account/UsersPage'))
const PasswordPage = lazy(() => import('../features/account/PasswordPage'))
const NotFoundPage = lazy(() => import('../features/NotFoundPage'))

const block = 'animate-pulse rounded-lg bg-muted/70 motion-reduce:animate-none'

/**
 * Shown while a screen's code downloads: the rough shape of a dashboard screen (title, a row of
 * tiles, a large panel) instead of text. Screen readers still hear that the page is loading.
 */
function ScreenLoading() {
  return (
    <div role="status" className="space-y-6">
      <span className="sr-only">Loading the page…</span>
      <div className={`${block} h-8 w-48`} aria-hidden="true" />
      <div className="grid grid-cols-2 gap-4 lg:grid-cols-4" aria-hidden="true">
        {[0, 1, 2, 3].map((tile) => (
          <div key={tile} className={`${block} h-24`} />
        ))}
      </div>
      <div className={`${block} h-72`} aria-hidden="true" />
    </div>
  )
}

/** The login screen has no dashboard shape; while it loads the page simply shows its background. */
function BlankLoading() {
  return (
    <div role="status" className="sr-only">
      Loading the page…
    </div>
  )
}

const screen = (element: ReactNode, fallback: ReactNode = <ScreenLoading />) => (
  <Suspense fallback={fallback}>{element}</Suspense>
)

export default function AppRoutes() {
  return (
    <Routes>
      {/* Standalone, outside the dashboard shell. */}
      <Route path="/login" element={screen(<LoginPage />, <BlankLoading />)} />
      <Route path="/signup" element={screen(<SignupPage />, <BlankLoading />)} />

      {/* Dashboard shell with persistent sidebar + top bar; signed-in users only (UI-06). */}
      <Route element={<RequireAuth />}>
        <Route element={<AppLayout />}>
          <Route index element={<Navigate to="/overview" replace />} />
          <Route path="overview" element={screen(<OverviewPage />)} />
          <Route path="incidents" element={screen(<LatestIncidentPage />)} />
          <Route path="incidents/:incidentId" element={screen(<InvestigationPage />)} />
          <Route path="remediations" element={screen(<LatestRemediationPage />)} />
          <Route path="remediations/:remediationId" element={screen(<RemediationPage />)} />
          <Route path="deployments" element={screen(<DeploymentsPage />)} />
          <Route path="history" element={screen(<HistoryPage />)} />
          <Route path="alert-rules" element={screen(<AlertRulesPage />)} />
          <Route path="services" element={screen(<ServicesPage />)} />
          <Route path="users" element={screen(<UsersPage />)} />
          <Route path="account/password" element={screen(<PasswordPage />)} />
          <Route path="*" element={screen(<NotFoundPage />)} />
        </Route>
      </Route>
    </Routes>
  )
}
