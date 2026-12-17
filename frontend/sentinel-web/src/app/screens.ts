/**
 * The code of each screen, one chunk each, so the first load carries only the shell and the screen
 * opened. The router renders them; links load them early (preloadScreen).
 */
export const screenCode = {
  login: () => import('../features/auth/LoginPage'),
  signup: () => import('../features/auth/SignupPage'),
  overview: () => import('../features/overview/OverviewPage'),
  latestIncident: () => import('../features/investigation/LatestIncidentPage'),
  investigation: () => import('../features/investigation/InvestigationPage'),
  latestRemediation: () => import('../features/remediation/LatestRemediationPage'),
  remediation: () => import('../features/remediation/RemediationPage'),
  deployments: () => import('../features/deployments/DeploymentsPage'),
  history: () => import('../features/history/HistoryPage'),
  alertRules: () => import('../features/alert-rules/AlertRulesPage'),
  services: () => import('../features/services/ServicesPage'),
  users: () => import('../features/account/UsersPage'),
  settings: () => import('../features/settings/SettingsPage'),
  password: () => import('../features/account/PasswordPage'),
  notFound: () => import('../features/NotFoundPage'),
} as const

type ScreenCode = (typeof screenCode)[keyof typeof screenCode]

/** What a link opens. The "latest" pages forward to an incident or a fix, so that screen is loaded too. */
const codeByPath: Record<string, readonly ScreenCode[]> = {
  '/overview': [screenCode.overview],
  '/incidents': [screenCode.latestIncident, screenCode.investigation],
  '/remediations': [screenCode.latestRemediation, screenCode.remediation],
  '/deployments': [screenCode.deployments],
  '/history': [screenCode.history],
  '/services': [screenCode.services],
  '/users': [screenCode.users],
  '/settings': [screenCode.settings],
  '/account/password': [screenCode.password],
}

/**
 * Downloads a screen's code when its link is pointed at or focused, so the click opens it at once.
 * The browser downloads each chunk once. A failure is left for the click, which shows it.
 */
export function preloadScreen(path: string): void {
  for (const load of codeByPath[path] ?? []) load().catch(() => undefined)
}
