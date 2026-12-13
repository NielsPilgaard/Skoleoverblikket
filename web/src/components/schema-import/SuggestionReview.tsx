import type { CourseDto, RoomDto, StaffDto } from '../../api/client'
import { weekdayLabel } from '../../lib/weekdays'
import { Select } from '../ui/select'
import type { SchemaSuggestions, UnresolvedName } from './useSchemaSuggestions'

const EMPTY_LABEL = { course: 'Vælg fag...', teacher: 'Vælg lærer...', room: 'Intet lokale' }

interface SuggestionReviewProps {
  suggestions: SchemaSuggestions
  courses: CourseDto[]
  teachers: StaffDto[]
  rooms: RoomDto[]
  isSaving: boolean
  error: string | null
  onAcceptAll: () => void
}

const lessons = (count: number) => `${count} ${count === 1 ? 'lektion' : 'lektioner'}`

/** Above the grid while an import is open: names to pick, lessons without a place, and "Tilføj alle". */
export function SuggestionReview({
  suggestions,
  courses,
  teachers,
  rooms,
  isSaving,
  error,
  onAcceptAll,
}: SuggestionReviewProps) {
  const { placed, unplaced, unresolved, picks, pick, clear } = suggestions
  // Replacing a lesson someone already made takes its own click.
  const readyCount = placed.filter((s) => s.isReady && !s.existing).length
  const replacing = placed.filter((s) => s.existing).length
  const options: Record<UnresolvedName['kind'], { id: string; name: string }[]> = {
    course: courses,
    teacher: teachers,
    room: rooms,
  }

  return (
    <section
      data-testid="schema-suggestions"
      className="mb-6 bg-amber-50 border border-amber-200 rounded-xl p-4 space-y-4"
    >
      <div className="max-w-prose">
        <h2 className="text-sm font-semibold text-gray-900">
          {placed.length > 0
            ? `${lessons(placed.length)} klar til gennemsyn`
            : 'Ingen flere lektioner at tilføje'}
        </h2>
        <p className="mt-0.5 text-sm text-gray-700">
          Lektionerne er læst af AI og kan indeholde fejl. Sammenlign med jeres gamle skema. Intet
          er gemt, før du tilføjer det.
        </p>
        {replacing > 0 && (
          <p className="mt-1 text-sm text-gray-700">
            {lessons(replacing)} vil erstatte noget, der allerede er i skemaet. Dem tilføjer du en
            ad gangen.
          </p>
        )}
      </div>

      {unresolved.length > 0 && placed.length > 0 && (
        <div>
          <h3 className="text-sm font-semibold text-gray-900">Navne, vi ikke kunne genkende</h3>
          <p className="mt-0.5 mb-3 text-sm text-gray-700">
            Vælg, hvad de svarer til. Valget gælder alle lektioner med navnet. Mangler et fag, en
            lærer eller et lokale på listen, skal det oprettes først.
            {unresolved.some((name) => name.kind === 'room') &&
              ' Uden et valgt lokale bliver lektionen tilføjet uden lokale.'}
          </p>
          <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
            {unresolved.map((name) => (
              <Select
                key={name.key}
                label={`${name.label} (${lessons(name.lessons)})`}
                options={[
                  { value: '', label: EMPTY_LABEL[name.kind] },
                  ...options[name.kind].map((o) => ({ value: o.id, label: o.name })),
                ]}
                value={picks[name.key] ?? ''}
                onChange={(id) => pick(name.key, id)}
                disabled={isSaving}
                testId={`schema-import-pick-${name.kind}`}
              />
            ))}
          </div>
        </div>
      )}

      {unplaced.length > 0 && (
        <div data-testid="schema-import-unplaced">
          <h3 className="text-sm font-semibold text-gray-900">Lektioner uden plads i skemaet</h3>
          <p className="mt-0.5 text-sm text-gray-700">
            Tidspunktet passer ikke med lektionsstrukturen, eller der var to lektioner på samme tid.
            Tilføj dem selv, hvis de skal med.
          </p>
          <ul className="mt-2 text-sm text-gray-800 list-disc pl-5">
            {unplaced.map((s, i) => (
              <li key={i}>
                {[`${weekdayLabel(s.weekday)} ${s.fileTime}`.trim(), s.courseName, s.teacherName]
                  .filter(Boolean)
                  .join(' · ')}
              </li>
            ))}
          </ul>
        </div>
      )}

      {error && (
        <p role="alert" className="text-sm text-red-600">
          {error}
        </p>
      )}

      <div className="flex flex-wrap gap-2">
        <button
          type="button"
          onClick={clear}
          disabled={isSaving}
          data-testid="schema-suggestions-clear"
          className="px-3 py-2 text-sm text-gray-700 border border-gray-300 bg-white rounded-lg hover:bg-gray-50 disabled:opacity-50"
        >
          {placed.length > 0 ? 'Drop resten' : 'Luk'}
        </button>
        {placed.length > 0 && (
          <button
            type="button"
            onClick={onAcceptAll}
            disabled={isSaving || readyCount === 0}
            data-testid="schema-suggestions-accept-all"
            className="px-3 py-2 text-sm bg-brand-600 text-white rounded-lg hover:bg-brand-700 disabled:opacity-50 disabled:cursor-not-allowed"
          >
            {isSaving ? `Tilføjer... ${readyCount} tilbage` : `Tilføj alle (${readyCount})`}
          </button>
        )}
      </div>
    </section>
  )
}
