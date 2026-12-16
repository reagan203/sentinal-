import { defineConfig, devices } from '@playwright/test'

/**
 * Live user flows (e2e/live): the real dashboard against the real API, worker and LLM, no mocks.
 * Nothing is started for you: run the backend (compose.sentinel.yml + compose.ai.yml) and
 * `npm run dev` first. See e2e/live/README.md.
 *
 * Every test records a video and a trace, so a passing run doubles as a demo recording.
 * One worker: the flows share one backend, and the sidebar's Remediation link opens the newest fix.
 */
export default defineConfig({
  testDir: './e2e/live',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  // An incident runs through five agents and a simulated pipeline: minutes, not seconds.
  timeout: 10 * 60_000,
  expect: { timeout: 15_000 },
  reporter: [['list'], ['html', { open: 'never', outputFolder: 'playwright-report/live' }]],
  outputDir: 'test-results/live',
  use: {
    ...devices['Desktop Chrome'],
    viewport: { width: 1440, height: 900 },
    baseURL: process.env.SENTINEL_WEB_URL ?? 'http://localhost:5173',
    video: 'on',
    trace: 'on',
    screenshot: 'on',
    // Slows each action slightly so the recording is watchable. LIVE_SLOWMO=0 turns it off.
    launchOptions: { slowMo: Number(process.env.LIVE_SLOWMO ?? 250) },
  },
})
