import { Navigate, Route, Routes } from 'react-router'
import AppLayout from './AppLayout'
import NotFoundPage from '../features/NotFoundPage'
import LoginPage from '../features/auth/LoginPage'
import OverviewPage from '../features/overview/OverviewPage'
import InvestigationPage from '../features/investigation/InvestigationPage'
import RemediationPage from '../features/remediation/RemediationPage'
import DeploymentsPage from '../features/deployments/DeploymentsPage'
import HistoryPage from '../features/history/HistoryPage'
import { RequireAuth } from '../auth/guards'

export default function AppRoutes() {
  return (
    <Routes>
      {/* Standalone, outside the dashboard shell. */}
      <Route path="/login" element={<LoginPage />} />

      {/* Dashboard shell with persistent sidebar + top bar; signed-in users only (UI-06). */}
      <Route element={<RequireAuth />}>
        <Route element={<AppLayout />}>
          <Route index element={<Navigate to="/overview" replace />} />
          <Route path="overview" element={<OverviewPage />} />
          <Route path="incidents/:incidentId" element={<InvestigationPage />} />
          <Route path="remediations/:remediationId" element={<RemediationPage />} />
          <Route path="deployments" element={<DeploymentsPage />} />
          <Route path="history" element={<HistoryPage />} />
          <Route path="*" element={<NotFoundPage />} />
        </Route>
      </Route>
    </Routes>
  )
}
