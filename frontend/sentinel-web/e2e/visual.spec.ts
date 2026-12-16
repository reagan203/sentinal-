import { expect, test } from '@playwright/test'
import { prepare, STATES, WIDTHS } from './support'

/**
 * UI-T36: dark-theme baselines. Screenshots depend on the OS font stack and rasteriser, so a
 * baseline is only meaningful on the platform that produced it. Baselines are committed for the
 * platforms listed here (file suffix -<platform>); other platforms skip the comparison instead of
 * failing on font differences. See e2e/README.md for adding Linux baselines from CI's container.
 */
const BASELINE_PLATFORMS = ['win32']

for (const width of WIDTHS) {
  for (const state of STATES) {
    test(`UI-T36 ${state.name} ${width}px dark`, async ({ page }) => {
      test.skip(!BASELINE_PLATFORMS.includes(process.platform), `No ${process.platform} baselines committed`)
      await prepare(page, width, 'dark')
      await state.open(page)
      // Same pointer position every run, in an empty corner: the left edge would open the sidebar over the page.
      await page.mouse.move(width - 1, 0)
      await expect(page).toHaveScreenshot(`${state.name}-${width}.png`, { fullPage: true })
    })
  }
}
