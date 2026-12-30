import { useState } from 'react'
import type {
  LeftOutReason,
  LostContentDto,
  ScheduleImportClassDto,
  ScheduleImportLessonDto,
  ScheduleImportPreview,
} from '../../api/generated/types.gen'
import { pluralize } from '../../lib/pluralize'
import { weekdayLabel } from '../../lib/weekdays'
import { Modal } from '../Modal'
import { primaryButton, secondaryButton } from './buttons'

const REASONS: Record<LeftOutReason, string> = {
  NoCourse: 'har intet fag',
  NoTeacher: 'har ingen lærer',
  Weekend: 'ligger i weekenden',
  NoTime: 'passer ikke med klassens egne lektionstider',
  Parallel: 'ligger samtidig med en anden lektion i klassen',
  ExtraTeacher: 'har flere lærere, og skemaet viser kun én lærer og én pædagog',
}

const RESOURCES: Record<string, string> = {
  TeacherDoubleBooked: 'Lærer',
  RoomDoubleBooked: 'Lokale',
  AideDoubleBooked: 'Pædagog',
}

const shortDate = (iso: string) =>
  new Date(`${iso}T00:00:00`).toLocaleDateString('da-DK', { day: 'numeric', month: 'long' })

const lessonText = (l: ScheduleImportLessonDto) =>
  [
    `${weekdayLabel(l.weekday)} ${l.startTime.slice(0, 5)}`,
    l.courseName,
    l.teacherName,
    l.aideName,
    l.roomName,
  ]
    .filter(Boolean)
    .join(' · ')

function lostText(lost: LostContentDto): string {
  const dates = lost.dates ?? []
  const plans = dates.filter((d) => d.hasWeekPlan).map((d) => shortDate(d.date))
  const substitutes = dates.flatMap((d) =>
    (d.substitutes ?? []).map((name) => `${name} den ${shortDate(d.date)}`)
  )
  return [
    plans.length > 0 && `Ugeplan for ${plans.join(', ')}`,
    substitutes.length > 0 && `Vikar: ${substitutes.join(', ')}`,
    lost.earlierWeeks > 0 &&
      `Ugeplan fra ${pluralize(lost.earlierWeeks, 'tidligere uge', 'tidligere uger')}`,
  ]
    .filter(Boolean)
    .join('. ')
}

function LessonList({ title, lines }: { title: string; lines: string[] }) {
  if (lines.length === 0) return null
  return (
    <div>
      <p className="text-sm font-semibold text-gray-900">{title}</p>
      <ul className="mt-1 text-sm text-gray-700 space-y-0.5">
        {lines.map((line, i) => (
          <li key={i} className="break-words">
            {line}
          </li>
        ))}
      </ul>
    </div>
  )
}

function ClassChanges({ klasse }: { klasse: ScheduleImportClassDto }) {
  const { added = [], changed = [], removed = [], unchangedCount } = klasse
  const summary =
    [
      added.length > 0 && pluralize(added.length, 'ny', 'nye'),
      changed.length > 0 && pluralize(changed.length, 'ændret', 'ændrede'),
      removed.length > 0 && pluralize(removed.length, 'fjernet', 'fjernede'),
    ]
      .filter(Boolean)
      .join(' · ') || 'Ingen ændringer'

  return (
    <details data-testid={`schedule-import-class-${klasse.className}`}>
      <summary className="px-4 py-3 min-h-11 cursor-pointer text-sm hover:bg-gray-50">
        <span className="font-semibold text-gray-900">{klasse.className}</span>
        {klasse.isNew && <span className="text-gray-600"> (ny klasse)</span>}
        <span className="text-gray-600"> · {summary}</span>
      </summary>
      <div className="px-4 pb-4 space-y-3">
        <p className="text-sm text-gray-600">
          {klasse.newSchemaFrom
            ? `Får et nyt skema fra ${shortDate(klasse.newSchemaFrom)}.${
                klasse.currentSchemaName ? ` "${klasse.currentSchemaName}" slutter dagen før.` : ''
              }`
            : `"${klasse.currentSchemaName}" bliver ændret.`}{' '}
          {unchangedCount > 0 &&
            `${pluralize(unchangedCount, 'lektion er', 'lektioner er')} som før.`}
        </p>
        <LessonList title="Nye" lines={added.map(lessonText)} />
        <LessonList
          title="Ændrede"
          lines={changed.flatMap(({ before, after }) =>
            before && after ? [`${lessonText(before)} → ${lessonText(after)}`] : []
          )}
        />
        <LessonList title="Fjernede" lines={removed.map(lessonText)} />
      </div>
    </details>
  )
}

interface ScheduleImportReviewProps {
  preview: ScheduleImportPreview
  skippedRows: number
  isPending: boolean
  error: string | null
  onBack: () => void
  onApply: () => void
}

/** Everything the import would change. Nothing is saved until the button is pressed. */
export function ScheduleImportReview({
  preview,
  skippedRows,
  isPending,
  error,
  onBack,
  onApply,
}: ScheduleImportReviewProps) {
  const [confirming, setConfirming] = useState(false)
  const { items = [], classes = [], conflicts = [], shared = [], leftOut = [], lost = [] } = preview
  const created = items.filter((i) => i.action === 'Create').length

  return (
    <div className="max-w-3xl space-y-6" data-testid="schedule-import-review">
      <div className="space-y-1">
        <h2 className="text-lg font-semibold text-gray-900">Se ændringerne igennem</h2>
        <p className="text-sm text-gray-600">
          Intet er gemt endnu. Tryk på en klasse for at se dens lektioner.
          {created > 0 &&
            ` ${pluralize(created, 'navn', 'navne')} fra filen bliver oprettet hos jer.`}
        </p>
      </div>

      {lost.length > 0 && (
        <section
          data-testid="schedule-import-lost"
          className="rounded-xl border border-amber-300 bg-amber-50 px-4 py-3 space-y-2"
        >
          <h3 className="text-sm font-semibold text-amber-900">Det her bliver slettet</h3>
          <ul className="text-sm text-amber-900 space-y-1">
            {lost.map((l, i) => (
              <li key={i} className="break-words">
                <span className="font-medium">
                  {l.className}, {weekdayLabel(l.weekday).toLowerCase()} {l.startTime.slice(0, 5)},{' '}
                  {l.courseName}:
                </span>{' '}
                {lostText(l)}
              </li>
            ))}
          </ul>
        </section>
      )}

      <section aria-label="Klasser" className="space-y-2">
        <h3 className="text-base font-semibold text-gray-900">
          {pluralize(classes.length, 'klasse', 'klasser')}
        </h3>
        <div className="divide-y divide-gray-100 border border-gray-200 rounded-xl bg-white">
          {classes.map((c) => (
            <ClassChanges key={c.classId} klasse={c} />
          ))}
        </div>
      </section>

      {conflicts.length > 0 && (
        <section
          data-testid="schedule-import-conflicts"
          className="rounded-xl border border-red-200 bg-red-50 px-4 py-3 space-y-2"
        >
          <h3 className="text-sm font-semibold text-red-800">
            {pluralize(conflicts.length, 'dobbeltbooking', 'dobbeltbookinger')}
          </h3>
          <p className="text-sm text-red-800">
            I kan godt indlæse skemaet og rette dem bagefter. Ligger lektionerne i hver sin uge,
            står det ikke i filen fra Untis.
          </p>
          <ul className="text-sm text-red-800 space-y-1">
            {conflicts.map((c, i) => (
              <li key={i} className="break-words">
                {RESOURCES[c.type ?? '']} <span className="font-medium">{c.resourceName}</span>,{' '}
                {weekdayLabel(c.weekday).toLowerCase()} {c.startTime?.slice(0, 5)}:{' '}
                {c.slotACourseName} i {c.slotAClassName} og {c.slotBCourseName} i {c.slotBClassName}
              </li>
            ))}
          </ul>
        </section>
      )}

      {leftOut.length > 0 && (
        <details
          data-testid="schedule-import-left-out"
          className="rounded-xl border border-gray-200 bg-white"
        >
          <summary className="px-4 py-3 min-h-11 cursor-pointer text-sm font-semibold text-gray-900">
            {pluralize(leftOut.length, 'lektion', 'lektioner')} kommer ikke helt med
          </summary>
          <ul className="px-4 pb-4 text-sm text-gray-700 space-y-1">
            {leftOut.map((l, i) => (
              <li key={i} className="break-words">
                {[
                  l.className,
                  `${weekdayLabel(l.weekday).toLowerCase()} ${l.period}. lektion`,
                  l.courseName,
                  l.teacherName,
                ]
                  .filter(Boolean)
                  .join(', ')}{' '}
                {REASONS[l.reason]}
              </li>
            ))}
          </ul>
        </details>
      )}

      {shared.length > 0 && (
        <details
          data-testid="schedule-import-shared"
          className="rounded-xl border border-gray-200 bg-white"
        >
          <summary className="px-4 py-3 min-h-11 cursor-pointer text-sm font-semibold text-gray-900">
            {pluralize(shared.length, 'fælles lektion', 'fælles lektioner')}
          </summary>
          <div className="px-4 pb-4 space-y-2 text-sm text-gray-700">
            <p>
              Klasserne har lektionen sammen. I klassens skema står den som en dobbeltbooking af
              læreren. Det skal I ikke rette.
            </p>
            <ul className="space-y-1">
              {shared.map((s, i) => (
                <li key={i} className="break-words">
                  {weekdayLabel(s.weekday)} {s.period}. lektion, {s.courseName}:{' '}
                  {s.classNames?.join(', ')}
                </li>
              ))}
            </ul>
          </div>
        </details>
      )}

      {skippedRows > 0 && (
        <p className="text-sm text-gray-600">
          {pluralize(skippedRows, 'linje', 'linjer')} i filen har ingen klasse eller intet tidspunkt
          og kommer ikke med. Det er for eksempel møder.
        </p>
      )}

      {error && (
        <p role="alert" data-testid="schedule-import-error" className="text-sm text-red-600">
          {error}
        </p>
      )}

      <div className="flex flex-wrap gap-3">
        <button
          type="button"
          onClick={onBack}
          disabled={isPending}
          data-testid="schedule-import-back"
          className={secondaryButton}
        >
          Ret navne
        </button>
        <button
          type="button"
          onClick={() => (lost.length > 0 ? setConfirming(true) : onApply())}
          disabled={isPending || classes.length === 0}
          data-testid="schedule-import-apply"
          className={primaryButton}
        >
          {isPending ? 'Indlæser...' : 'Indlæs skema'}
        </button>
      </div>

      {confirming && (
        <Modal isOpen onClose={() => setConfirming(false)} title="Slet ugeplaner og vikarer?">
          <p className="px-6 py-5 text-sm text-gray-700">
            {pluralize(lost.length, 'lektion', 'lektioner')} mister det, der står i ugeplanen, eller
            sin vikar. Det kan ikke fortrydes.
          </p>
          <div className="px-6 py-4 border-t border-gray-100 flex flex-wrap justify-end gap-3">
            <button type="button" onClick={() => setConfirming(false)} className={secondaryButton}>
              Annuller
            </button>
            <button
              type="button"
              onClick={() => {
                setConfirming(false)
                onApply()
              }}
              data-testid="schedule-import-confirm"
              className="min-h-11 px-4 py-2 text-sm bg-red-600 text-white rounded-lg hover:bg-red-700 transition-colors"
            >
              Indlæs og slet
            </button>
          </div>
        </Modal>
      )}
    </div>
  )
}
