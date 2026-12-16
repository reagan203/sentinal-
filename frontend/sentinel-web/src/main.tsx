import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import App from './App.tsx'

/**
 * Starts the MSW browser worker in development when VITE_ENABLE_MSW=true, and always in the
 * Playwright build (`vite build --mode e2e`, UI-13). Both guards are replaced at build time, so a
 * normal production build drops MSW entirely and never starts it.
 */
async function enableMocking(): Promise<void> {
  const mockBuild = import.meta.env.DEV || import.meta.env.MODE === 'e2e'
  if (!mockBuild || !(import.meta.env.MODE === 'e2e' || import.meta.env.VITE_ENABLE_MSW === 'true')) {
    return
  }
  const { worker, installE2eScenarios } = await import('./mocks/browser')
  await worker.start({ onUnhandledRequest: 'bypass' })
  if (import.meta.env.MODE === 'e2e') installE2eScenarios()
}

enableMocking().then(() => {
  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      <App />
    </StrictMode>,
  )
})
