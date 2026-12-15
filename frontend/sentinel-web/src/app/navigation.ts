import {
  Archive,
  FileSearch,
  Gavel,
  Radio,
  Send,
  type LucideIcon,
} from 'lucide-react'
import { screens } from '@/lib/precinct'

export interface NavItem {
  /** Screen name shown in the sidebar. */
  label: string
  /** Page heading; the same plain SRS name as the label. */
  title: string
  /** Destination path. Dynamic sections point at a representative placeholder id. */
  to: string
  /** Path prefix used to decide whether this item is the active section. */
  section: string
  /** Short description shown in the top bar for the active section. */
  description: string
  /** Icon rendered beside the label in the sidebar. */
  icon: LucideIcon
  /**
   * Listed in the sidebar only with mock data: its `to` is a fixture id that a real backend may not
   * have. The section still exists (routes, top bar) in both modes.
   */
  mockOnly?: boolean
}

export const navItems: NavItem[] = [
  {
    label: screens.overview.title,
    title: screens.overview.title,
    to: '/overview',
    section: '/overview',
    description: 'Patrol status for every service, open cases and error-rate trends.',
    icon: Radio,
  },
  {
    label: screens.investigation.title,
    title: screens.investigation.title,
    to: '/incidents/INC-1042',
    section: '/incidents',
    description: 'Live case log, sealed evidence and the suspect lineup.',
    icon: FileSearch,
  },
  {
    label: screens.remediation.title,
    title: screens.remediation.title,
    // Remediation ids are UUIDs only (no key like INC-1042): this is INC-1042's fix in fixtures/inc-1042.
    // There is no "latest remediation" endpoint, so a real backend has no id to link to here.
    to: '/remediations/00000300-0000-4000-8000-000000000300',
    section: '/remediations',
    description: 'Proposed fix, diff, sandbox results and the approval decision.',
    icon: Gavel,
    mockOnly: true,
  },
  {
    label: screens.deployments.title,
    title: screens.deployments.title,
    to: '/deployments',
    section: '/deployments',
    description: 'Pipeline stages from staging to production and recovery verification.',
    icon: Send,
  },
  {
    label: screens.history.title,
    title: screens.history.title,
    to: '/history',
    section: '/history',
    description: 'Closed cases and downloadable incident reports.',
    icon: Archive,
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

/** The sidebar's links: everything, minus fixture-only links when the app talks to a real backend. */
export function visibleNavItems(mockData: boolean): NavItem[] {
  return navItems.filter((item) => mockData || !item.mockOnly)
}
