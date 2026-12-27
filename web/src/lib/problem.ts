/** The human-readable message from an API error (RFC 7807 ProblemDetails `detail`), if any. */
export function problemDetail(err: unknown): string | null {
  if (err && typeof err === 'object' && 'detail' in err) {
    const detail = (err as { detail?: unknown }).detail
    if (typeof detail === 'string' && detail.length > 0) return detail
  }
  return null
}

/** The HTTP status in an API error (RFC 7807 ProblemDetails `status`), if any. */
export function problemStatus(err: unknown): number | null {
  if (err && typeof err === 'object' && 'status' in err) {
    const status = (err as { status?: unknown }).status
    if (typeof status === 'number') return status
  }
  return null
}

/** The refusal of a lektionsstruktur that would delete lessons: what to ask, and how many it is. */
export function lostLessons(err: unknown): { message: string; count: number } | null {
  const message = problemDetail(err)
  if (problemStatus(err) !== 409 || message === null) return null
  return { message, count: (err as { lessonCount?: number }).lessonCount ?? 0 }
}
