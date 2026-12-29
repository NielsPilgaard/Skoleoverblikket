import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import {
  postApiV1ScheduleImportApplyMutation,
  postApiV1ScheduleImportPreviewMutation,
  postApiV1ScheduleImportReadMutation,
} from '../../api/generated/@tanstack/react-query.gen'
import type {
  ImportedSchedule,
  ScheduleImportChoice,
  ScheduleImportPreview,
} from '../../api/generated/types.gen'
import { SITE_URL } from '../../constants/site'
import { pluralize } from '../../lib/pluralize'
import { problemDetail, problemStatus } from '../../lib/problem'
import { toIsoDate } from '../../utils/isoWeek'
import { DatePicker } from '../DatePicker'
import { SpinnerIcon } from '../ui/icons'
import { primaryButton } from './buttons'
import { ScheduleImportNames } from './ScheduleImportNames'
import { ScheduleImportReview } from './ScheduleImportReview'

const MAX_BYTES = 10 * 1024 * 1024
/** Untis files about students. They are stopped here, so they never leave the computer. */
const STUDENT_FILE = /GPU0(10|15|17)/i

/** The exports to press in Untis, by the names on its buttons, and the file each one makes. */
const EXPORTS = [
  { button: 'Skema', number: 1 },
  { button: 'Klasse', number: 3 },
  { button: 'Lærer', number: 4 },
  { button: 'Lokaler', number: 5 },
  { button: 'Fag', number: 6 },
]

/** A file the school has renamed is read as the timetable, as in the API. */
const fileNumber = (file: File) => Number(/GPU(\d{3})/i.exec(file.name)?.[1] ?? 1)

function fileProblem(files: File[]): string | null {
  const student = files.find((f) => STUDENT_FILE.test(f.name))
  if (student) {
    return `${student.name} har oplysninger om elever. Af hensyn til børnenes privatliv læser vi den ikke. Vælg kun GPU001 og GPU003 til GPU006.`
  }
  if (files.length > 0 && !files.some((f) => fileNumber(f) === 1)) {
    return 'Skema (GPU001.TXT) mangler. Vælg den sammen med de andre filer.'
  }
  return files.reduce((sum, f) => sum + f.size, 0) > MAX_BYTES
    ? 'Filerne må højst fylde 10 MB tilsammen.'
    : null
}

/** Whole-school skema import: pick the files and a date, answer for unknown names, look it through, save. */
export function ScheduleImportTab() {
  const today = toIsoDate(new Date())
  const [files, setFiles] = useState<File[]>([])
  const [startDate, setStartDate] = useState(today)
  const [schedule, setSchedule] = useState<ImportedSchedule | null>(null)
  const [choices, setChoices] = useState<ScheduleImportChoice[]>([])
  const [preview, setPreview] = useState<ScheduleImportPreview | null>(null)
  const [step, setStep] = useState<'files' | 'names' | 'review'>('files')
  const queryClient = useQueryClient()
  const read = useMutation(postApiV1ScheduleImportReadMutation())
  const check = useMutation(postApiV1ScheduleImportPreviewMutation())
  const apply = useMutation(postApiV1ScheduleImportApplyMutation())

  const loadPreview = async (
    nextSchedule: ImportedSchedule,
    nextChoices: ScheduleImportChoice[]
  ) => {
    const result = await check.mutateAsync({
      body: { schedule: nextSchedule, startDate, choices: nextChoices },
    })
    setPreview(result)
    setStep(result.items?.some((i) => !i.action) ? 'names' : 'review')
  }

  // The mutations keep their own errors, and those are what the page shows.
  const run = (action: () => Promise<void>) => void action().catch(() => undefined)

  const localProblem = fileProblem(files)
  const chosen = new Set(files.map(fileNumber))
  const missing = EXPORTS.filter((e) => !chosen.has(e.number)).map((e) => e.button)
  const isReading = read.isPending || check.isPending
  const error = read.error ?? check.error
  const unknownFormat = problemStatus(read.error) === 415

  if (apply.isSuccess) {
    return (
      <div
        role="status"
        data-testid="schedule-import-done"
        className="bg-green-50 border border-green-200 rounded-xl px-4 py-4 space-y-3"
      >
        <p className="font-semibold text-green-800">Skemaet er indlæst</p>
        <p className="text-sm text-green-800">
          {pluralize(apply.data.lessonCount, 'lektion', 'lektioner')} i{' '}
          {pluralize(apply.data.classCount, 'klasse', 'klasser')}. Når I ændrer skemaet i Untis, kan
          I indlæse det igen her. Så bliver lektionerne opdateret.
        </p>
        <Link
          to="/klasser"
          className="inline-block text-sm font-medium text-green-900 underline hover:text-green-950"
        >
          Se klassernes skemaer
        </Link>
      </div>
    )
  }

  if (step === 'names' && schedule && preview) {
    return (
      <ScheduleImportNames
        items={preview.items ?? []}
        timeSlots={preview.timeSlots ?? []}
        choices={choices}
        onChange={setChoices}
        onBack={() => setStep('files')}
        onNext={() => run(() => loadPreview(schedule, choices))}
        isPending={check.isPending}
        error={check.error ? (problemDetail(check.error) ?? 'Noget gik galt. Prøv igen.') : null}
      />
    )
  }

  if (step === 'review' && schedule && preview) {
    return (
      <ScheduleImportReview
        preview={preview}
        skippedRows={schedule.skippedRows}
        isPending={apply.isPending || check.isPending}
        error={
          apply.error
            ? (problemDetail(apply.error) ?? 'Skemaet blev ikke indlæst. Prøv igen.')
            : null
        }
        onBack={() => {
          apply.reset()
          setStep('names')
        }}
        onApply={() =>
          run(async () => {
            try {
              await apply.mutateAsync({
                body: {
                  import: { schedule, startDate, choices },
                  confirmedLosses: preview.lost?.length ?? 0,
                },
              })
            } catch (e) {
              // Someone wrote in an ugeplan meanwhile: show what would be lost now.
              if (problemStatus(e) === 409) await loadPreview(schedule, choices)
              throw e
            }
            // Klasser, fag, medarbejdere, lokaler and every skema can have changed.
            await queryClient.invalidateQueries()
          })
        }
      />
    )
  }

  return (
    <form
      className="max-w-2xl space-y-6"
      onSubmit={(e) => {
        e.preventDefault()
        if (files.length === 0 || localProblem || isReading) return
        check.reset()
        run(async () => {
          const result = await read.mutateAsync({ body: { files } })
          setSchedule(result)
          await loadPreview(result, choices)
        })
      }}
    >
      <div className="space-y-1">
        <h2 className="text-lg font-semibold text-gray-900">Hele skolens skema fra Untis</h2>
        <p className="text-sm text-gray-600">
          Indlæs alle klassers skemaer på én gang, og gør det igen, når I har ændret noget i Untis.
          Du ser ændringerne, før noget bliver gemt.
        </p>
      </div>

      <div className="space-y-2">
        <p className="text-sm font-bold text-gray-800">1. Hent fem filer i Untis</p>
        <p className="text-sm text-gray-600">
          Tryk på <strong>Filer</strong> øverst i Untis, så på <strong>Import/eksport</strong>, og
          vælg <strong>Export TXT file (CSV, DIF)</strong>. Tryk så på de fem her, én ad gangen, og
          tryk <strong>OK</strong> hver gang uden at ændre noget. Gem alle fem filer i samme mappe.
        </p>
        <ul
          data-testid="schedule-import-exports"
          className="rounded-xl border border-gray-200 bg-white divide-y divide-gray-100 text-sm"
        >
          {EXPORTS.map(({ button, number }) => (
            <li key={number} className="flex items-center gap-3 px-4 py-2.5">
              <strong className="w-20 text-gray-900">{button}</strong>
              <span className="text-gray-500">GPU00{number}.TXT</span>
              {chosen.has(number) && (
                <span className="ml-auto font-medium text-green-700">✓ Valgt</span>
              )}
            </li>
          ))}
        </ul>
        <p className="text-sm text-gray-600">Du skal ikke hente noget om elever.</p>
      </div>

      <div className="space-y-2">
        <label htmlFor="schedule-import-files" className="block text-sm font-bold text-gray-800">
          2. Vælg filerne her
        </label>
        <p className="text-sm text-gray-600">Vælg alle filerne på én gang.</p>
        <input
          id="schedule-import-files"
          type="file"
          multiple
          accept=".txt,.csv"
          data-testid="schedule-import-files"
          disabled={isReading}
          onChange={(e) => {
            read.reset()
            check.reset()
            setFiles([...(e.target.files ?? [])])
          }}
          className="block w-full text-sm text-gray-600 file:mr-4 file:py-2.5 file:px-4 file:rounded-lg file:border-0 file:text-sm file:font-medium file:bg-brand-50 file:text-brand-700 hover:file:bg-brand-100"
        />
        {files.length > 0 && !localProblem && missing.length > 0 && (
          <p data-testid="schedule-import-missing" className="text-sm text-amber-800">
            Mangler: {missing.join(', ')}. Uden dem ser du forkortelser i stedet for navne.
          </p>
        )}
        <p className="text-xs text-gray-500">Vi gemmer ikke filerne, og der bruges ikke AI.</p>
      </div>

      <div className="space-y-2">
        <p id="schedule-import-date-label" className="text-sm font-bold text-gray-800">
          3. Fra hvilken dato?
        </p>
        <div className="max-w-xs">
          <DatePicker
            value={startDate}
            onChange={setStartDate}
            labelId="schedule-import-date-label"
            testId="schedule-import-date"
          />
        </div>
        <p className="text-sm text-gray-600" data-testid="schedule-import-date-hint">
          {startDate <= today
            ? 'Klassernes nuværende skemaer bliver ændret.'
            : `Klasserne får et nyt skema fra den dag, og det gamle slutter dagen før.${
                new Date(`${startDate}T00:00:00`).getDay() === 1
                  ? ''
                  : ' Vælg helst en mandag, for ugeplanen viser ét skema om ugen.'
              }`}
        </p>
      </div>

      {localProblem ? (
        <p role="alert" data-testid="schedule-import-error" className="text-sm text-red-600">
          {localProblem}
        </p>
      ) : unknownFormat ? (
        <div
          role="alert"
          data-testid="schedule-import-unknown"
          className="rounded-xl border border-amber-300 bg-amber-50 px-4 py-3 text-sm text-amber-900 space-y-3"
        >
          <p>
            Vi kender ikke formatet endnu. Send filen til os, så sørger vi for, at den kan indlæses.
            Skriv til os, så svarer vi med, hvordan I sender den.
          </p>
          <a
            href={`${SITE_URL}/book-demo?emne=flytning`}
            target="_blank"
            rel="noopener noreferrer"
            data-testid="schedule-import-help"
            className="inline-flex items-center min-h-11 px-4 py-2 font-medium bg-brand-600 text-white rounded-lg hover:bg-brand-700 transition-colors"
          >
            Skriv til os
          </a>
          <p>
            Vil I i gang i dag, kan I indlæse én klasse ad gangen fra Excel eller PDF: Åbn klassens
            skema under{' '}
            <Link to="/klasser" className="font-medium underline">
              Klasser
            </Link>
            , og tryk <strong>Importer skema</strong>.
          </p>
        </div>
      ) : (
        error && (
          <p role="alert" data-testid="schedule-import-error" className="text-sm text-red-600">
            {problemDetail(error) ?? 'Filerne kunne ikke læses. Prøv igen.'}
          </p>
        )
      )}

      <button
        type="submit"
        disabled={files.length === 0 || !!localProblem || isReading}
        data-testid="schedule-import-read"
        className={`${primaryButton} inline-flex items-center gap-2`}
      >
        {isReading && <SpinnerIcon className="w-4 h-4 shrink-0" />}
        {isReading ? 'Læser filerne...' : 'Se ændringerne'}
      </button>
    </form>
  )
}
