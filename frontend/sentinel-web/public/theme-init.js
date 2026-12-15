/*
 * Picks the shift before first paint so there is no theme flash; ThemeProvider takes over after.
 * Loaded as a plain, same-origin, render-blocking script (no inline code, so a strict CSP can use
 * script-src 'self'). Keep the key and the 07:00-18:59 day window in step with src/theme and
 * src/lib/precinct.ts.
 */
;(function () {
  var mode = null
  try {
    mode = localStorage.getItem('sentinel.shiftMode')
  } catch (e) {
    /* storage blocked: fall back to the clock */
  }
  var hour = new Date().getHours()
  var night = mode === 'night' || (mode !== 'day' && (hour < 7 || hour >= 19))
  if (night) document.documentElement.classList.add('dark')
})()
