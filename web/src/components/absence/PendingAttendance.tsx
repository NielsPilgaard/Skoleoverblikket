import { Link } from 'react-router-dom'
import type { PendingAttendanceDto } from '../../api/generated/types.gen'
import { todayIso } from '../../lib/absence'

function attendanceLink(p: PendingAttendanceDto) {
  const params = new URLSearchParams({ dato: todayIso() })
  if (p.checkpoint === 'EndOfDay') params.set('trin', 'slut')
  return `/fravaer/fremmoede/${p.classId}?${params}`
}

function lessonText(p: PendingAttendanceDto) {
  const lesson = p.isNow
    ? `Nu: ${p.courseName}`
    : `${p.courseName} kl. ${p.lessonStart.slice(0, 5)}`
  return p.checkpoint === 'EndOfDay' ? `${lesson} · dagens slutning` : lesson
}

/**
 * Today's klasser missing fremmøde. The API sorts the klasse the teacher is in now (or next) first,
 * so it gets one big button and the rest stay small.
 */
export function PendingAttendance({
  pending,
  testId,
}: {
  pending: readonly PendingAttendanceDto[]
  testId?: string
}) {
  if (pending.length === 0) return null
  const [first, ...rest] = pending

  return (
    <div className="bg-amber-50 border border-amber-200 rounded-xl p-4" data-testid={testId}>
      <p className="text-sm font-medium text-amber-900 mb-2">Fremmøde mangler i dag</p>
      <Link
        to={attendanceLink(first)}
        data-testid={`attendance-pending-${first.classId}`}
        className="flex items-center justify-between gap-3 rounded-xl bg-brand-600 px-4 py-3 text-white hover:bg-brand-700"
      >
        <span className="min-w-0">
          <span className="block text-base font-semibold">
            Notér fremmøde for {first.className}
          </span>
          <span className="block text-sm text-brand-100">{lessonText(first)}</span>
        </span>
        <span aria-hidden className="text-xl">
          →
        </span>
      </Link>
      {rest.length > 0 && (
        <div className="flex flex-wrap gap-2 mt-3">
          {rest.map((p) => (
            <Link
              key={`${p.classId}-${p.checkpoint}`}
              to={attendanceLink(p)}
              data-testid={`attendance-pending-${p.classId}`}
              className="px-3 py-2 rounded-lg bg-white border border-amber-300 text-sm font-medium text-amber-900 hover:bg-amber-100"
            >
              {p.className}
              <span className="font-normal"> · {lessonText(p)}</span>
            </Link>
          ))}
        </div>
      )}
    </div>
  )
}
