import { BrowserRouter } from 'react-router'
import AppRoutes from './app/router'
import { QueryProvider } from './app/QueryProvider'
import { AuthProvider } from './auth/AuthProvider'

export default function App() {
  return (
    <QueryProvider>
      <AuthProvider>
        <BrowserRouter>
          <AppRoutes />
        </BrowserRouter>
      </AuthProvider>
    </QueryProvider>
  )
}
