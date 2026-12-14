import {
  History,
  LayoutDashboard,
  Rocket,
  Search,
  Wrench,
  type LucideIcon,
} from 'lucide-react'

export interface NavItem {
  /** Visible label in the sidebar. */
  label: string
  /** Destination path. Dynamic sections point at a representative placeholder id. */
  to: string
  /** Path prefix used to decide whether this item is the active section. */
  section: string
  /** Short description shown in the top bar for the active section. */
  description: string
  /** Icon rendered beside the label in the sidebar. */
  icon: LucideIcon
}

export const navItems: NavItem[] = [
  {
    label: 'Overview',
    to: '/overview',
    section: '/overview',
    description: 'Service health, active incidents and error-rate trends.',
    icon: LayoutDashboard,
  },
  {
    label: 'Investigation',
    to: '/incidents/INC-1042',
    section: '/incidents',
    description: 'Live incident timeline, evidence and ranked hypotheses.',
    icon: Search,
  },
  {
    label: 'Remediation',
    to: '/remediations/REM-1042',
    section: '/remediations',
    description: 'Proposed fix, diff, sandbox results and approval.',
    icon: Wrench,
  },
  {
    label: 'Deployments',
    to: '/deployments',
    section: '/deployments',
    description: 'Pipeline stages, environments and recovery verification.',
    icon: Rocket,
  },
  {
    label: 'History',
    to: '/history',
    section: '/history',
    description: 'Resolved incidents and downloadable reports.',
    icon: History,
  },
]

/** True when the current path belongs to this nav item's section. */
export function isSectionActive(pathname: string, section: string): boolean {
  return pathname === section || pathname.startsWith(`${section}/`)
}

/** The nav item whose section matches the current path, if any. */
export function activeSection(pathname: string): NavItem | undefined {
  return navItems.find((item) => isSectionActive(pathname, item.section))
}
