import type { StaffRole } from '../api/client'

/** Danish label for a staff role, as shown in lists, filters and pickers. */
export const STAFF_ROLE_LABELS: Record<StaffRole, string> = {
  Teacher: 'Lærer',
  Aide: 'Pædagog',
  Substitute: 'Vikar',
}

export function staffRoleLabel(role: StaffRole): string {
  return STAFF_ROLE_LABELS[role]
}
