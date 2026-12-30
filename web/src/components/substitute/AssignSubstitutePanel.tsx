import { useEffect, useRef, useState } from 'react'
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query'
import {
  getApiV1ClassesByClassIdWeekPlanQueryKey,
  getApiV1StaffAvailableOptions,
  putApiV1WeekPlansByWeekPlanIdSlotsBySlotIdSubstituteMutation,
} from '../../api/generated/@tanstack/react-query.gen'
import type { WeekPlanPersonDto } from '../../api/client'
import { problemDetail } from '../../lib/problem'
import { staffRoleLabel } from '../../lib/staffRole'

interface AssignSubstitutePanelProps {
  weekPlanId: string
  slotId: string
  classId: string
  isoYear: number
  isoWeek: number
  weekday: number
  timeSlotId: string
  courseName: string
  weekdayLabel: string
  startTime: string
  /** Everyone on the lektion, and those who have left it but still have a vikar that week. */
  staff: WeekPlanPersonDto[]
  schemaId: string | null
  onClose: () => void
}

export function AssignSubstitutePanel({
  weekPlanId,
  slotId,
  classId,
  isoYear,
  isoWeek,
  weekday,
  timeSlotId,
  courseName,
  weekdayLabel,
  startTime,
  staff,
  schemaId,
  onClose,
}: AssignSubstitutePanelProps) {
  const qc = useQueryClient()
  const panelRef = useRef<HTMLDivElement>(null)
  const onLesson = staff.filter((p) => !p.hasLeft)
  const covered = staff.filter((p) => p.substitute)
  // With several people on the lektion, the admin says who is absent before picking a vikar.
  // Worked out from who is on it now, since a refresh can change that while the panel is open.
  const [chosenId, setChosenId] = useState<string | null>(null)
  const absentId =
    (onLesson.length === 1 ? onLesson[0] : onLesson.find((p) => p.id === chosenId))?.id ?? null

  const weekPlanQueryKey = getApiV1ClassesByClassIdWeekPlanQueryKey({
    path: { classId },
    query: { isoYear, isoWeek, ...(schemaId ? { schemaId } : {}) },
  })

  const { data: availability, isLoading } = useQuery(
    getApiV1StaffAvailableOptions({ query: { isoYear, isoWeek, weekday, timeSlotId } })
  )

  const assignMutation = useMutation({
    ...putApiV1WeekPlansByWeekPlanIdSlotsBySlotIdSubstituteMutation(),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: weekPlanQueryKey })
      onClose()
    },
  })

  function assign(absentStaffId: string, substituteId: string | null) {
    assignMutation.mutate({
      path: { weekPlanId, slotId },
      body: { absentStaffId, substituteId },
    })
  }

  // Close on Escape
  useEffect(() => {
    function onKey(e: KeyboardEvent) {
      if (e.key === 'Escape') onClose()
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onClose])

  // Trap focus inside panel
  useEffect(() => {
    panelRef.current?.focus()
  }, [])

  return (
    <>
      {/* Backdrop */}
      <div className="fixed inset-0 z-40 bg-black/30" onClick={onClose} aria-hidden="true" />

      {/* Slide-over panel */}
      <div
        ref={panelRef}
        tabIndex={-1}
        className="fixed inset-y-0 right-0 z-50 flex w-full max-w-sm flex-col bg-white shadow-xl focus:outline-hidden"
        role="dialog"
        aria-modal="true"
        aria-label="Tildel vikar"
        data-testid="assign-substitute-panel"
      >
        {/* Header */}
        <div className="flex items-start justify-between px-5 py-4 border-b border-gray-200">
          <div>
            <h2 className="font-display text-base font-semibold text-gray-900">Tildel vikar</h2>
            <p className="text-xs text-gray-500 mt-0.5">
              {courseName} · {weekdayLabel} {startTime.slice(0, 5)}
            </p>
          </div>
          <button
            onClick={onClose}
            className="ml-4 text-gray-400 hover:text-gray-600 transition-colors"
            aria-label="Luk"
            data-testid="close-substitute-panel"
          >
            <svg
              width="20"
              height="20"
              viewBox="0 0 24 24"
              fill="none"
              stroke="currentColor"
              strokeWidth="2"
            >
              <line x1="18" y1="6" x2="6" y2="18" />
              <line x1="6" y1="6" x2="18" y2="18" />
            </svg>
          </button>
        </div>

        {/* Body */}
        <div className="flex-1 overflow-y-auto px-5 py-4 space-y-5">
          {/* Current substitutes */}
          {covered.map((p) => (
            <div
              key={p.id}
              className="flex items-center justify-between gap-3 rounded-lg border border-amber-200 bg-amber-50 px-4 py-2"
              data-testid={`current-substitute-${p.id}`}
            >
              <p className="min-w-0 text-sm text-amber-900 break-words">
                <span className="font-medium">{p.substitute?.name}</span> er vikar for {p.name}
              </p>
              <button
                type="button"
                onClick={() => assign(p.id, null)}
                disabled={assignMutation.isPending}
                aria-label={`Fjern vikar for ${p.name}`}
                className="min-h-11 shrink-0 text-sm text-red-600 hover:text-red-800 font-medium disabled:opacity-50"
                data-testid={`remove-substitute-${p.id}`}
              >
                Fjern vikar
              </button>
            </div>
          ))}

          {onLesson.length > 1 && (
            <fieldset>
              <legend className="text-sm font-bold text-gray-800 mb-1">Hvem er fraværende?</legend>
              {onLesson.map((p) => (
                <label
                  key={p.id}
                  className="flex min-h-11 cursor-pointer items-center gap-3 rounded-lg px-3 text-sm hover:bg-gray-50"
                >
                  <input
                    type="radio"
                    name="absent-person"
                    checked={absentId === p.id}
                    onChange={() => setChosenId(p.id)}
                    className="h-4 w-4 accent-brand-600"
                    data-testid={`absent-person-${p.id}`}
                  />
                  <span className="font-medium">{p.name}</span>
                </label>
              ))}
            </fieldset>
          )}

          {absentId && isLoading && (
            <div className="text-sm text-gray-400 text-center animate-pulse py-6">
              Henter ledige medarbejdere...
            </div>
          )}

          {absentId && !isLoading && availability && (
            <>
              {/* Available staff */}
              {(availability.available ?? []).length > 0 && (
                <div>
                  <h3 className="text-xs font-semibold text-gray-500 uppercase tracking-wide mb-2">
                    Ledige nu
                  </h3>
                  <ul className="space-y-1">
                    {(availability.available ?? []).map((s) => (
                      <li key={s.id}>
                        <button
                          type="button"
                          onClick={() => assign(absentId, s.id)}
                          disabled={assignMutation.isPending}
                          className="w-full flex items-center justify-between rounded-lg px-3 py-2.5 text-sm hover:bg-green-50 hover:text-green-900 transition-colors disabled:opacity-50 group"
                          data-testid={`assign-staff-${s.id}`}
                        >
                          <span className="font-medium">{s.name}</span>
                          <span className="text-xs text-gray-400 group-hover:text-green-600">
                            {staffRoleLabel(s.role)}
                          </span>
                        </button>
                      </li>
                    ))}
                  </ul>
                </div>
              )}

              {(availability.available ?? []).length === 0 && (
                <p className="text-sm text-gray-400 text-center py-4">
                  Ingen ledige medarbejdere på dette tidspunkt
                </p>
              )}

              {/* Busy staff */}
              {(availability.busy ?? []).length > 0 && (
                <div>
                  <h3 className="text-xs font-semibold text-gray-500 uppercase tracking-wide mb-2">
                    Alle medarbejdere
                  </h3>
                  <ul className="space-y-1">
                    {(availability.busy ?? []).map((s) => (
                      <li key={s.id}>
                        <div className="flex items-center justify-between rounded-lg px-3 py-2.5 text-sm opacity-50">
                          <span className="font-medium text-gray-600">{s.name}</span>
                          <span className="text-xs text-gray-400 text-right max-w-[55%] truncate">
                            {s.conflictDescription}
                          </span>
                        </div>
                      </li>
                    ))}
                  </ul>
                </div>
              )}
            </>
          )}

          {assignMutation.isError && (
            <p className="text-sm text-red-600">
              {problemDetail(assignMutation.error) ?? 'Der opstod en fejl. Prøv igen.'}
            </p>
          )}
        </div>
      </div>
    </>
  )
}
