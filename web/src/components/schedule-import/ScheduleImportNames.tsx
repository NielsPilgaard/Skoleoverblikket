import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import {
  getApiV1ClassesOptions,
  getApiV1CoursesOptions,
  getApiV1RoomsOptions,
  getApiV1StaffOptions,
} from '../../api/generated/@tanstack/react-query.gen'
import type {
  ScheduleImportChoice,
  ScheduleImportItemDto,
  ScheduleImportKind,
  TimeSlotDto,
} from '../../api/generated/types.gen'
import { pluralize } from '../../lib/pluralize'
import { Select } from '../ui/select'
import type { SelectOption } from '../ui/select/Select'
import { primaryButton, secondaryButton } from './buttons'

const KINDS: { kind: ScheduleImportKind; title: string; help?: string }[] = [
  { kind: 'Class', title: 'Klasser' },
  {
    kind: 'Period',
    title: 'Lektioner',
    help: 'Filen har kun numre på lektionerne. Vælg, hvornår de ligger hos jer.',
  },
  { kind: 'Course', title: 'Fag' },
  { kind: 'Teacher', title: 'Medarbejdere' },
  { kind: 'Room', title: 'Lokaler' },
]

const CREATE = 'create'
const SKIP = 'skip'

interface ScheduleImportNamesProps {
  items: ScheduleImportItemDto[]
  timeSlots: TimeSlotDto[]
  choices: ScheduleImportChoice[]
  onChange: (choices: ScheduleImportChoice[]) => void
  onBack: () => void
  onNext: () => void
  isPending: boolean
  error: string | null
}

/** What each name in the file is here. Only those we don't recognise need an answer; the rest can be corrected. */
export function ScheduleImportNames({
  items,
  timeSlots,
  choices,
  onChange,
  onBack,
  onNext,
  isPending,
  error,
}: ScheduleImportNamesProps) {
  const { data: classes } = useQuery(getApiV1ClassesOptions())
  const { data: courses } = useQuery(getApiV1CoursesOptions())
  const { data: staff } = useQuery(getApiV1StaffOptions())
  const { data: rooms } = useQuery(getApiV1RoomsOptions())
  const [showKnown, setShowKnown] = useState(false)
  // Fixed while the page is open, so a row doesn't jump away when it gets an answer.
  const [unknownAtFirst] = useState(
    () => new Set(items.filter((i) => !i.action).map((i) => `${i.kind} ${i.key}`))
  )

  const toOption = (x: { id?: string; name?: string }): SelectOption => ({
    value: x.id ?? '',
    label: x.name ?? '',
  })
  const existing: Record<ScheduleImportKind, SelectOption[]> = {
    Class: (classes ?? []).map(toOption),
    Course: (courses ?? []).map(toOption),
    Teacher: (staff ?? []).filter((s) => s.role !== 'Substitute').map(toOption),
    Room: (rooms ?? []).map(toOption),
    Period: timeSlots.map((t, i) => ({
      value: t.id,
      label: `${t.label || `${i + 1}. lektion`} (${t.startTime.slice(0, 5)}–${t.endTime.slice(0, 5)})`,
    })),
  }

  const valueFor = (item: ScheduleImportItemDto): string => {
    const answer = choices.find((c) => c.kind === item.kind && c.key === item.key) ?? item
    if (answer.action === 'Create') return CREATE
    if (answer.action === 'Skip') return SKIP
    return answer.action === 'Use' ? (answer.targetId ?? '') : ''
  }

  const answer = (changed: ScheduleImportItemDto[], value: string) =>
    onChange([
      ...choices.filter((c) => !changed.some((i) => i.kind === c.kind && i.key === c.key)),
      ...changed.map(
        (i): ScheduleImportChoice => ({
          kind: i.kind,
          key: i.key,
          action: value === CREATE ? 'Create' : value === SKIP ? 'Skip' : 'Use',
          targetId: value === CREATE || value === SKIP ? null : value,
        })
      ),
    ])

  const isUnknown = (i: ScheduleImportItemDto) => unknownAtFirst.has(`${i.kind} ${i.key}`)
  const missing = items.filter((i) => valueFor(i) === '').length
  const knownCount = items.filter((i) => !isUnknown(i)).length

  return (
    <div className="max-w-3xl space-y-6" data-testid="schedule-import-names">
      <div className="space-y-1">
        <h2 className="text-lg font-semibold text-gray-900">Hvad er navnene fra filen?</h2>
        <p className="text-sm text-gray-600">
          {unknownAtFirst.size === 0
            ? 'Vi genkendte alle navne i filen.'
            : `Vi genkendte ikke ${pluralize(unknownAtFirst.size, 'navn', 'navne')}. Vælg, hvad hvert navn svarer til hos jer, eller opret det. Vi husker dine svar til næste gang.`}
        </p>
      </div>

      {KINDS.map(({ kind, title, help }) => {
        const shown = items.filter((i) => i.kind === kind && (showKnown || isUnknown(i)))
        const unanswered = shown.filter((i) => valueFor(i) === '')
        if (shown.length === 0) return null
        return (
          <section key={kind} className="space-y-2" aria-label={title}>
            <div className="flex flex-wrap items-center justify-between gap-2">
              <h3 className="text-base font-semibold text-gray-900">{title}</h3>
              {kind !== 'Period' && unanswered.length > 1 && (
                <button
                  type="button"
                  onClick={() => answer(unanswered, CREATE)}
                  data-testid={`schedule-import-create-all-${kind}`}
                  className={secondaryButton}
                >
                  Opret alle {unanswered.length}
                </button>
              )}
            </div>
            {help && <p className="text-sm text-gray-600">{help}</p>}
            <ul className="divide-y divide-gray-100 border border-gray-200 rounded-xl bg-white">
              {shown.map((item) => (
                <li
                  key={item.key}
                  className="px-4 py-3 flex flex-col sm:flex-row sm:items-center gap-2 sm:gap-4"
                >
                  <div className="sm:flex-1 min-w-0">
                    <p className="text-sm font-medium text-gray-900 break-words">
                      {item.name}
                      {item.name !== item.key && kind !== 'Period' && (
                        <span className="font-normal text-gray-500"> ({item.key})</span>
                      )}
                    </p>
                    <p className="text-xs text-gray-500">
                      {pluralize(item.lessonCount, 'lektion', 'lektioner')} i filen
                    </p>
                  </div>
                  <Select
                    className="sm:w-72"
                    label={`${item.name} er`}
                    hideLabel
                    testId={`schedule-import-${kind}-${item.key}`}
                    value={valueFor(item)}
                    onChange={(value) => answer([item], value)}
                    options={[
                      { value: '', label: 'Vælg...', disabled: true },
                      ...(kind === 'Period'
                        ? []
                        : [{ value: CREATE, label: `Opret "${item.name}"` }]),
                      { value: SKIP, label: 'Tag ikke med' },
                      ...existing[kind],
                    ]}
                  />
                </li>
              ))}
            </ul>
          </section>
        )
      })}

      {knownCount > 0 && (
        <button
          type="button"
          onClick={() => setShowKnown((s) => !s)}
          data-testid="schedule-import-show-known"
          className="min-h-11 text-sm font-medium text-brand-700 underline hover:text-brand-800"
        >
          {showKnown ? 'Skjul dem, vi genkendte' : `Se og ret de ${knownCount}, vi genkendte`}
        </button>
      )}

      {error && (
        <p role="alert" data-testid="schedule-import-error" className="text-sm text-red-600">
          {error}
        </p>
      )}

      <div className="flex flex-wrap items-center gap-3">
        <button type="button" onClick={onBack} className={secondaryButton}>
          Tilbage
        </button>
        <button
          type="button"
          onClick={onNext}
          disabled={missing > 0 || isPending}
          data-testid="schedule-import-next"
          className={primaryButton}
        >
          {isPending ? 'Finder ændringerne...' : 'Se ændringerne'}
        </button>
        {missing > 0 && (
          <p className="text-sm text-gray-600">
            {pluralize(missing, 'navn', 'navne')} mangler et svar
          </p>
        )}
      </div>
    </div>
  )
}
