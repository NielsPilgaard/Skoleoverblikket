import { useMemo, useState } from 'react'
import type { CourseDto, RoomDto, SlotDto, StaffDto } from '../../api/client'
import type { ImportedSlotSuggestion } from '../../api/generated/types.gen'
import { WEEKDAY_NUM } from '../../lib/weekdays'

/** A lesson from the imported file that has a place in the grid. Ids are null until the admin picks one. */
export interface Suggestion extends ImportedSlotSuggestion {
  timeSlotId: string
  /** The lesson already in the cell. Accepting the suggestion replaces it. */
  existing: SlotDto | null
  /** Everyone on the lesson once it is accepted. */
  staffIds: string[]
  isReady: boolean
}

/** A name from the file that isn't at the school. One pick fills every lesson that has it. */
export interface UnresolvedName {
  key: string
  kind: 'course' | 'teacher' | 'room'
  label: string
  lessons: number
}

interface Lists {
  courses: CourseDto[]
  staff: StaffDto[]
  rooms: RoomDto[]
  /** Existing lessons by time slot id, then weekday number. */
  slotMap: Record<string, Record<number, SlotDto>>
}

const courseKey = (s: ImportedSlotSuggestion) => `course:${s.courseName}`
// Many schedules name no lærer. Then the admin picks one per fag.
const teacherKey = (s: ImportedSlotSuggestion) =>
  s.teacherName ? `teacher:${s.teacherName}` : `teacher-for:${s.courseName}`
const roomKey = (s: ImportedSlotSuggestion) => `room:${s.roomName}`

const sameCell = (a: ImportedSlotSuggestion, b: ImportedSlotSuggestion) =>
  a.timeSlotId === b.timeSlotId && a.weekday === b.weekday

/**
 * The file names one lærer per lesson. They replace the first lærer on it, and everyone else stays, since the file
 * doesn't say they have left.
 */
function withTeacher(existing: SlotDto | null, teacherId: string | null, staff: StaffDto[]) {
  const ids = existing?.staff?.map((p) => p.id) ?? []
  if (!teacherId || ids.includes(teacherId)) return ids
  const replaced = ids.find((id) => staff.find((p) => p.id === id)?.role === 'Teacher')
  return replaced ? ids.map((id) => (id === replaced ? teacherId : id)) : [teacherId, ...ids]
}

/** The lessons read from an imported schedule, until each is added to the schema or removed. */
export function useSchemaSuggestions({ courses, staff, rooms, slotMap }: Lists) {
  const [imported, setImported] = useState<ImportedSlotSuggestion[]>([])
  const [picks, setPicks] = useState<Record<string, string>>({})

  const placed = useMemo(
    () =>
      imported.flatMap((s): Suggestion[] => {
        if (!s.timeSlotId) return []
        const courseId = s.courseId ?? (picks[courseKey(s)] || null)
        const teacherId = s.teacherId ?? (picks[teacherKey(s)] || null)
        const roomId = s.roomId ?? (picks[roomKey(s)] || null)
        const existing = slotMap[s.timeSlotId]?.[WEEKDAY_NUM[s.weekday]] ?? null
        const alreadyThere =
          existing?.courseId === courseId &&
          !!existing?.staff?.some((p) => p.id === teacherId) &&
          (existing?.roomId ?? null) === roomId
        if (existing && alreadyThere) return []
        return [
          {
            ...s,
            timeSlotId: s.timeSlotId,
            courseId,
            courseName: courses.find((c) => c.id === courseId)?.name ?? s.courseName,
            teacherId,
            teacherName: staff.find((p) => p.id === teacherId)?.name ?? s.teacherName,
            roomId,
            roomName: rooms.find((r) => r.id === roomId)?.name ?? s.roomName,
            existing,
            staffIds: withTeacher(existing, teacherId, staff),
            isReady: !!courseId && !!teacherId,
          },
        ]
      }),
    [imported, picks, courses, staff, rooms, slotMap]
  )

  const unresolved = useMemo(() => {
    const names = new Map<string, UnresolvedName>()
    const add = (key: string, kind: UnresolvedName['kind'], label: string) => {
      const name = names.get(key) ?? { key, kind, label, lessons: 0 }
      names.set(key, { ...name, lessons: name.lessons + 1 })
    }
    for (const s of imported) {
      if (!s.timeSlotId) continue
      if (!s.courseId) add(courseKey(s), 'course', `Fag: ${s.courseName}`)
      if (!s.teacherId) {
        add(
          teacherKey(s),
          'teacher',
          s.teacherName ? `Lærer: ${s.teacherName}` : `Lærer til ${s.courseName}`
        )
      }
      if (!s.roomId && s.roomName) add(roomKey(s), 'room', `Lokale: ${s.roomName}`)
    }
    const order = ['course', 'teacher', 'room']
    return [...names.values()].sort((a, b) => order.indexOf(a.kind) - order.indexOf(b.kind))
  }, [imported])

  return {
    placed,
    /** Lessons the school's lesson times have no room for. */
    unplaced: useMemo(() => imported.filter((s) => !s.timeSlotId), [imported]),
    unresolved,
    picks,
    pick: (key: string, id: string) => setPicks((prev) => ({ ...prev, [key]: id })),
    at: (timeSlotId: string, weekday: number) =>
      placed.find((s) => s.timeSlotId === timeSlotId && WEEKDAY_NUM[s.weekday] === weekday) ?? null,
    start: (slots: ImportedSlotSuggestion[]) => {
      setPicks({})
      setImported(slots)
    },
    remove: (suggestion: Suggestion) =>
      setImported((prev) => prev.filter((s) => !sameCell(s, suggestion))),
    clear: () => setImported([]),
  }
}

export type SchemaSuggestions = ReturnType<typeof useSchemaSuggestions>
