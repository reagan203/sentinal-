import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import App from './App.tsx'

/**
 * Starts the MSW browser worker, but only in development and only when explicitly enabled with
 * VITE_ENABLE_MSW=true. The dynamic import sits behind the `import.meta.env.DEV` guard, which
 * Vite statically replaces with `false` in production builds, so MSW is dead-code-eliminated
 * from the production bundle and never starts there.
 */
async function enableMocking(): Promise<void> {
  if (!import.meta.env.DEV || import.meta.env.VITE_ENABLE_MSW !== 'true') {
    return
  }
  const { worker } = await import('./mocks/browser')
  await worker.start({ onUnhandledRequest: 'bypass' })
}

enableMocking().then(() => {
  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      <App />
    </StrictMode>,
  )
})
