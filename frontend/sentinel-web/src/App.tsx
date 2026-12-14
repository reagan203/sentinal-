import { BrowserRouter } from 'react-router'
import AppRoutes from './app/router'
import { QueryProvider } from './app/QueryProvider'

export default function App() {
  return (
    <QueryProvider>
      <BrowserRouter>
        <AppRoutes />
      </BrowserRouter>
    </QueryProvider>
  )
}
