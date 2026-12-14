import { setupWorker } from 'msw/browser'
import { handlers } from './handlers'

/** MSW worker for local development (browser). Started only via the dev-only path in main.tsx. */
export const worker = setupWorker(...handlers)
