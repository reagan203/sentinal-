import { defineConfig, devices } from '@playwright/test'

/**
 * UI-13: accessibility (UI-T35) and dark-theme visual baselines (UI-T36).
 *
 * Runs against a production preview of the e2e build (`vite build --mode e2e`), which serves the
 * INC-1042 mocks through MSW. Port 4180 keeps clear of the dev server on 5173. Determinism comes
 * from e2e/support.ts: a fixed clock (which also picks the theme), UTC, en-US and reduced motion.
 */
const PORT = 4180

export default defineConfig({
  testDir: './e2e',
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  retries: 0,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    ...devices['Desktop Chrome'],
    baseURL: `http://localhost:${PORT}`,
    timezoneId: 'UTC',
    locale: 'en-US',
    reducedMotion: 'reduce',
    trace: 'retain-on-failure',
  },
  expect: {
    toHaveScreenshot: {
      // 0.1% of the pixels. Baselines are compared only on the platform that made them (see
      // e2e/visual.spec.ts), where headless Chromium renders identically run to run; this leaves
      // room for sub-pixel font antialiasing (a 1440 px page is about 2 to 4 thousand pixels)
      // while a moved badge, a colour change or a missing line still fails.
      maxDiffPixelRatio: 0.001,
      animations: 'disabled',
      caret: 'hide',
      scale: 'css',
    },
  },
  projects: [
    { name: 'a11y', testMatch: /a11y\.spec\.ts/ },
    { name: 'visual', testMatch: /visual\.spec\.ts/ },
  ],
  webServer: {
    command: `npm run build:e2e && npx vite preview --outDir dist-e2e --port ${PORT} --strictPort`,
    url: `http://localhost:${PORT}`,
    // Always a fresh build: an old preview would test old code.
    reuseExistingServer: false,
    timeout: 180_000,
  },
})
