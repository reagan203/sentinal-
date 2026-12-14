import '@testing-library/jest-dom/vitest'
import * as matchers from '@testing-library/jest-dom/matchers'
import { cleanup } from '@testing-library/react'

// Register jest-dom matchers on the global `expect` (test.globals = true),
// then unmount React trees and reset the DOM between tests.
// `expect`/`afterEach` are Vitest globals.
expect.extend(matchers)

afterEach(() => {
  cleanup()
})
