import '@testing-library/jest-dom/vitest'
import * as matchers from '@testing-library/jest-dom/matchers'
import { cleanup } from '@testing-library/react'
import { resetRegisteredUsers } from '@/mocks/fixtures'
import { resetMockWrites } from '@/mocks/handlers'
import { server } from '@/mocks/server'

// Register jest-dom matchers on the global `expect` (test.globals = true).
// `expect`/`afterEach`/`beforeAll`/`afterAll` are Vitest globals.
expect.extend(matchers)

// MSW lifecycle: fail on any request without a handler, reset handler overrides between
// tests, and tear the server down at the end.
beforeAll(() => {
  server.listen({ onUnhandledRequest: 'error' })
})

// The hub URL is derived from the API base by default (UI-17). Screen tests stay on the polling
// path unless they pass their own stream, so no test opens a real connection.
beforeEach(() => {
  vi.stubEnv('VITE_HUB_URL', 'off')
})

afterEach(() => {
  cleanup()
  server.resetHandlers()
  // Accounts made by the mock sign-up must not leak into the next test.
  resetRegisteredUsers()
  // Nor may saved alert rules or a proposed rollback.
  resetMockWrites()
})

afterAll(() => {
  server.close()
})
