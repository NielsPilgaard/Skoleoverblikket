import { CheckIcon, CloseIcon } from '../ui/icons'
import type { Suggestion } from './useSchemaSuggestions'

interface SuggestionCardProps {
  suggestion: Suggestion
  disabled: boolean
  onAccept: () => void
  onReject: () => void
}

/** A lesson from the imported file, shown in its cell until it's added or removed. */
export function SuggestionCard({ suggestion, disabled, onAccept, onReject }: SuggestionCardProps) {
  const { courseId, courseName, teacherId, teacherName, roomId, roomName, existing, isReady } =
    suggestion
  return (
    <div
      data-testid="schema-suggestion"
      className={`h-full w-full flex gap-1 p-1.5 rounded-lg border-2 border-dashed text-left ${
        isReady ? 'border-brand-300 bg-brand-50/60' : 'border-amber-300 bg-amber-50'
      }`}
    >
      <div className="flex-1 min-w-0 flex flex-col gap-0.5">
        <span
          className={`text-xs font-semibold leading-tight line-clamp-1 ${courseId ? 'text-gray-800' : 'text-amber-800'}`}
        >
          {courseName}
        </span>
        <span
          className={`text-xs leading-tight line-clamp-1 ${teacherId ? 'text-gray-600' : 'text-amber-800'}`}
        >
          {teacherName ?? 'Vælg lærer'}
        </span>
        {existing ? (
          <span className="text-xs text-gray-500 leading-tight line-clamp-1">
            Erstatter {existing.courseName}
          </span>
        ) : (
          roomName && (
            <span
              className={`text-xs leading-tight line-clamp-1 ${roomId ? 'text-gray-500' : 'text-amber-800'}`}
            >
              {roomName}
            </span>
          )
        )}
      </div>
      <div className="flex flex-col justify-between shrink-0">
        <button
          type="button"
          onClick={onAccept}
          disabled={disabled || !isReady}
          aria-label={`Tilføj ${courseName}`}
          data-testid="schema-suggestion-accept"
          className="p-1.5 rounded-md bg-brand-600 text-white hover:bg-brand-700 disabled:bg-gray-200 disabled:text-gray-400"
        >
          <CheckIcon className="w-4 h-4" />
        </button>
        <button
          type="button"
          onClick={onReject}
          disabled={disabled}
          aria-label={`Fjern forslaget ${courseName}`}
          data-testid="schema-suggestion-reject"
          className="p-1.5 rounded-md text-gray-500 hover:bg-gray-200 disabled:opacity-50"
        >
          <CloseIcon className="w-4 h-4" />
        </button>
      </div>
    </div>
  )
}
