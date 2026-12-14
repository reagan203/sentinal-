import '@testing-library/jest-dom/vitest'
import * as matchers from '@testing-library/jest-dom/matchers'
import { cleanup } from '@testing-library/react'
import { server } from '@/mocks/server'

// Register jest-dom matchers on the global `expect` (test.globals = true).
// `expect`/`afterEach`/`beforeAll`/`afterAll` are Vitest globals.
expect.extend(matchers)

// MSW lifecycle: fail on any request without a handler, reset handler overrides between
// tests, and tear the server down at the end.
beforeAll(() => {
  server.listen({ onUnhandledRequest: 'error' })
})

afterEach(() => {
  cleanup()
  server.resetHandlers()
})

afterAll(() => {
  server.close()
})
