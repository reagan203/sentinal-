import { appendFileSync } from 'node:fs'
import path from 'node:path'
import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'
import { prepare, STATES, THEMES, WIDTHS } from './support'

// UI-T35: axe on every screen and state, at both widths, in both themes. Serious and critical
// findings fail. No rule is disabled and nothing is excluded.
const TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice']

for (const theme of THEMES) {
  for (const width of WIDTHS) {
    for (const state of STATES) {
      test(`UI-T35 ${state.name} ${width}px ${theme}`, async ({ page }, testInfo) => {
        await prepare(page, width, theme)
        await state.open(page)
        // Park the pointer, so no row is scanned in a hover state left by the last click. Hover
        // colours are covered by src/features/investigation/case-log-contrast.test.ts.
        await page.mouse.move(0, 0)
        const results = await new AxeBuilder({ page }).withTags(TAGS).analyze()
        const counts = { critical: 0, serious: 0, moderate: 0, minor: 0 }
        for (const violation of results.violations) counts[violation.impact ?? 'minor'] += 1
        testInfo.annotations.push({ type: 'axe', description: JSON.stringify(counts) })
        // One line per scan, for the UI-T35 report (test-results is git-ignored).
        appendFileSync(
          path.join(testInfo.project.outputDir, 'axe-summary.jsonl'),
          JSON.stringify({ state: state.name, width, theme, ...counts, rules: results.violations.map((v) => `${v.impact} ${v.id}`) }) + '\n',
        )
        const blocking = results.violations
          .filter((v) => v.impact === 'serious' || v.impact === 'critical')
          .map((v) => `${v.impact} ${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(' | ')}`)
        expect(blocking).toEqual([])
      })
    }
  }
}
