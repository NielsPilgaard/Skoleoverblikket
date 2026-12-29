import { todayIso } from './absence'

/** Whether a skema runs today. A missing date is open-ended, the same rule as ActiveSchemas in the API. */
export function runsToday(startDate?: string | null, endDate?: string | null): boolean {
  const today = todayIso()
  return (!startDate || startDate <= today) && (!endDate || endDate >= today)
}
