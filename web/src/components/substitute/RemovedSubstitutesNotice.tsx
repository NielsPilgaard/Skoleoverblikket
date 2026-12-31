import type { RemovedSubstituteDto } from '../../api/client'
import { formatLongDate } from '../../lib/absence'

interface RemovedSubstitutesNoticeProps {
  substitutes: RemovedSubstituteDto[]
  onClose: () => void
  testId: string
}

/** Vikarer a change to the skema took off their lektion, so the admin can tell them. Nothing when there are none. */
export function RemovedSubstitutesNotice({
  substitutes,
  onClose,
  testId,
}: RemovedSubstitutesNoticeProps) {
  if (substitutes.length === 0) return null
  return (
    <div
      role="status"
      className="mb-4 px-4 py-3 text-sm text-amber-800 bg-amber-50 border border-amber-200 rounded-lg flex items-start justify-between gap-4"
      data-testid={testId}
    >
      <div>
        <p className="font-medium">Disse vikarer er fjernet, fordi lektionen er ændret:</p>
        <ul className="my-1 list-disc pl-5">
          {substitutes.map((s, i) => (
            <li key={i}>
              {s.name}, {formatLongDate(s.date)}
            </li>
          ))}
        </ul>
        <p>Giv dem besked. Mangler der stadig en vikar, så find en i ugeplanen.</p>
      </div>
      <button
        type="button"
        onClick={onClose}
        className="shrink-0 px-3 py-1.5 font-medium rounded-lg border border-amber-300 hover:bg-amber-100"
        data-testid={`${testId}-close`}
      >
        Luk
      </button>
    </div>
  )
}
