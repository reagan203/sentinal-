import type { UserRole } from '@/api/generated/model/userRole.zod'

/**
 * Only Approver may approve, reject or roll back (docs/components/auth.md: Approver is required
 * on every write). This only hides controls; the server enforces the role on every request.
 */
export function canApprove(role: UserRole | null | undefined): boolean {
  return role === 'Approver'
}
