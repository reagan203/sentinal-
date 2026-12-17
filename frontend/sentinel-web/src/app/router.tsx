import { lazy, Suspense, type ReactNode } from 'react'
import { Navigate, Route, Routes } from 'react-router'
import AppLayout from './AppLayout'
import { RequireAuth } from '../auth/guards'
import { ScreenErrorBoundary } from '../components/ScreenErrorBoundary'
import { screenCode } from './screens'

const LoginPage = lazy(screenCode.login)
const SignupPage = lazy(screenCode.signup)
const OverviewPage = lazy(screenCode.overview)
const LatestIncidentPage = lazy(screenCode.latestIncident)
const InvestigationPage = lazy(screenCode.investigation)
const LatestRemediationPage = lazy(screenCode.latestRemediation)
const RemediationPage = lazy(screenCode.remediation)
const DeploymentsPage = lazy(screenCode.deployments)
const HistoryPage = lazy(screenCode.history)
const AlertRulesPage = lazy(screenCode.alertRules)
const ServicesPage = lazy(screenCode.services)
const UsersPage = lazy(screenCode.users)
const SettingsPage = lazy(screenCode.settings)
const PasswordPage = lazy(screenCode.password)
const NotFoundPage = lazy(screenCode.notFound)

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
  <ScreenErrorBoundary>
    <Suspense fallback={fallback}>{element}</Suspense>
  </ScreenErrorBoundary>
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
          <Route path="settings" element={screen(<SettingsPage />)} />
          <Route path="account/password" element={screen(<PasswordPage />)} />
          <Route path="*" element={screen(<NotFoundPage />)} />
        </Route>
      </Route>
    </Routes>
  )
}
