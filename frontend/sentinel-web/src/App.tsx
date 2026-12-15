import { BrowserRouter } from 'react-router'
import AppRoutes from './app/router'
import { QueryProvider } from './app/QueryProvider'
import { AuthProvider } from './auth/AuthProvider'
import { AppProviders } from './theme/AppProviders'

export default function App() {
  return (
    <AppProviders>
      <QueryProvider>
        <AuthProvider>
          <BrowserRouter>
            <AppRoutes />
          </BrowserRouter>
        </AuthProvider>
      </QueryProvider>
    </AppProviders>
  )
}
