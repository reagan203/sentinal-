/**
 * Screen names. The precinct theme lives in the visuals and section titles; the screens
 * themselves keep their plain SRS names so developers find them at a glance.
 */
export const screens = {
  overview: { title: 'Overview' },
  investigation: { title: 'Investigation' },
  remediation: { title: 'Remediation' },
  deployments: { title: 'Deployments' },
  history: { title: 'History' },
  alertRules: { title: 'Alert rules' },
  services: { title: 'Services' },
  users: { title: 'Users' },
  settings: { title: 'Settings' },
  password: { title: 'Change password' },
} as const satisfies Record<string, { title: string }>

export type Shift = 'day' | 'night'

/** Day shift runs 07:00 to 18:59 local time; the night watch covers the rest. */
const DAY_SHIFT_START_HOUR = 7
const NIGHT_WATCH_START_HOUR = 19

export function shiftAt(date: Date): Shift {
  const hour = date.getHours()
  return hour >= DAY_SHIFT_START_HOUR && hour < NIGHT_WATCH_START_HOUR ? 'day' : 'night'
}
