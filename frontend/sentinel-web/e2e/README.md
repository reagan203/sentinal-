# Playwright: accessibility (UI-T35) and visual baselines (UI-T36)

Both suites run against a production preview of the e2e build (`vite build --mode e2e`, port
4180), which serves the INC-1042 mocks through MSW. A normal production build contains neither MSW
nor the fake stream; the `e2e` mode is replaced at build time.

```powershell
npm run test:e2e:a11y      # axe, 9 screens and states x 375/1440 px x light/dark
npm run test:e2e:visual    # dark-theme screenshots, 9 screens and states x 375/1440 px
npx playwright install chromium   # once per machine
```

## Determinism

- **Clock:** `Date` is fixed (`page.clock.setFixedTime`). The theme follows the clock, so 10:00 UTC
  is the day shift (light) and 22:00 UTC the night watch (dark). Timers run normally, so React, MSW
  and axe are unaffected.
- **Timezone, locale, motion:** UTC, en-US, `prefers-reduced-motion: reduce`. Screenshots disable
  animations and hide the caret.
- **Live replay:** the e2e build's fake stream replays INC-1042 up to a fixed event at once and
  then stops (`sentinel.e2e.replayUntil` in sessionStorage): event 64 (resolved) for most screens,
  and event 36 (awaiting approval) for Remediation and the Reject dialog. No replay timers run.
- **Scenarios the fixture lacks:** `src/mocks/browser.ts` serves INC-1042 as awaiting approval,
  and a proposed rollback, when the matching sessionStorage flag is set. The e2e build only.
- **Pointer:** parked at (0, 0) before each scan or screenshot, so no element keeps the hover
  state of the last click.

## Baselines are win32 only

Screenshots depend on the OS fonts and rasteriser, so baselines are per platform (file suffix
`-win32`). They were generated on Windows 11 with Playwright 1.66 Chromium headless shell.
`visual.spec.ts` skips the comparison on any other platform, and CI (ubuntu) runs only the a11y
job. That choice keeps CI honest: comparing against Windows images on Linux would always fail, and
Linux images cannot be produced or reviewed from the Windows machine that owns this suite.

To add Linux baselines later, generate them in the Playwright container that matches the installed
version, review them, commit them, add `'linux'` to `BASELINE_PLATFORMS`, and add a visual job to
`frontend-ci.yml`:

```powershell
docker run --rm -v "${PWD}:/work" -w /work mcr.microsoft.com/playwright:v1.66.0-noble `
  bash -c "npm ci && npx playwright test --project=visual --update-snapshots"
```

## Tolerance

`maxDiffPixelRatio: 0.001` (0.1% of pixels). On the platform that made the baselines, three runs
in a row matched, and one run at zero tolerance matched pixel for pixel. The allowance only covers
sub-pixel font antialiasing after a browser update; a moved element, a colour change or a missing
line changes far more pixels.

## Updating baselines

```powershell
npx playwright test --project=visual --update-snapshots
```

Review every changed image before committing it.
