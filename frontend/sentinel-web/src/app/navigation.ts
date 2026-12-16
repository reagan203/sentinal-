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
  /** Destination path. Dynamic sections point at a page that opens the latest item. */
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
    // Incident keys are only known at run time, so this opens the latest incident (LatestIncidentPage).
    to: '/incidents',
    section: '/incidents',
    description: 'Live case log, sealed evidence and the suspect lineup.',
    icon: FileSearch,
  },
  {
    label: screens.remediation.title,
    title: screens.remediation.title,
    // Remediation ids are only known at run time, so this opens the latest fix (LatestRemediationPage).
    to: '/remediations',
    section: '/remediations',
    description: 'Proposed fix, diff, sandbox results and the approval decision.',
    icon: Gavel,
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
