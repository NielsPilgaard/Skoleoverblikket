import {
  getApiV1ClassesByClassIdSchemasBySchemaIdTimeSlots,
  postApiV1Classes,
  postApiV1ClassesByClassIdSchemas,
  postApiV1Courses,
  postApiV1Rooms,
  postApiV1Staff,
  putApiV1ClassesByClassIdSchemasBySchemaIdDaterange,
  putApiV1ClassesByClassIdSchemasBySchemaIdSlots,
  putApiV1ClassesById,
  putApiV1CoursesById,
  putApiV1RoomsById,
  putApiV1StaffById,
  putApiV1TimeSlotTemplate,
} from '../../src/api/generated/sdk.gen.ts'
import type { TimeSlotDto } from '../../src/api/generated/types.gen.ts'
import { isSame, MigrateError, nameKey } from './manifest.ts'
import type { Break, Manifest, Schema, StaffMember, TimeSlotTemplate } from './manifest.gen.ts'
import { type School, send } from './school.ts'

/** `path` is where in the manifest it comes from, such as schemas[3].slots[17]. */
export type Message = { path: string; text: string }

export type Step = {
  path: string
  sign: '+' | '~' | '='
  text: string
  run?: () => Promise<void>
}

export type Plan = {
  /** Nothing may be applied while there are any. */
  problems: Message[]
  warnings: Message[]
  steps: Step[]
  /** The school's ids of the manifest's schemas, known once the steps have run. */
  schemas: { label: string; classRef: Ref; ref: Ref }[]
}

/** A record the school has, or gets when its step runs. */
type Ref = { id?: string; name: string; alias?: string; email?: string | null }

export const DAYS = {
  Monday: 'mandag',
  Tuesday: 'tirsdag',
  Wednesday: 'onsdag',
  Thursday: 'torsdag',
  Friday: 'fredag',
}

const hhmm = (time: string) => time.slice(0, 5)
const minutes = (time: string) => Number(time.slice(0, 2)) * 60 + Number(time.slice(3, 5))
const clock = (total: number) =>
  `${String(Math.floor(total / 60)).padStart(2, '0')}:${String(total % 60).padStart(2, '0')}`

/**
 * Compares the manifest with the school and lists what it takes to make the school match, in the order to do it.
 * What the manifest doesn't mention is left alone, and nothing is ever deleted.
 *
 * Without a school only the file itself is checked, and references to something outside it are warnings.
 */
export function makePlan(manifest: Manifest, school: School | null): Plan {
  const problems: Message[] = []
  const warnings: Message[] = []
  const steps: Step[] = []
  const problem = (path: string, text: string) => problems.push({ path, text })

  const change = (
    path: string,
    label: string,
    changes: (string | false)[],
    run: Step['run'],
    to = steps
  ) => {
    const made = changes.filter(Boolean)
    to.push(
      made.length > 0
        ? { path, sign: '~', text: `${label}: ${made.join(', ')}`, run }
        : { path, sign: '=', text: label }
    )
  }

  // Ringetider
  const current = school?.template
  const currentBreaks = (current?.breaks ?? []).map((b) => ({
    start: hhmm(b.startTime),
    minutes: b.durationMinutes,
  }))
  // A file without pauser leaves the school's alone. They move the lektioner, so without the school we can't
  // say when those start.
  const template = manifest.timeSlotTemplate && {
    ...manifest.timeSlotTemplate,
    breaks: manifest.timeSlotTemplate.breaks ?? currentBreaks,
  }
  const pausesUnknown = !school && !manifest.timeSlotTemplate?.breaks
  const templateGrid = template && lessonStarts(template, problem)
  const schoolGrid = pausesUnknown ? null : (templateGrid ?? startsOf(school?.timeSlots ?? []))
  if (template) planTemplate(template)

  function planTemplate(wanted: TimeSlotTemplate & { breaks: Break[] }) {
    const path = 'timeSlotTemplate'
    const breaks = [...wanted.breaks].sort((a, b) => a.start.localeCompare(b.start))
    const inWords = (day: TimeSlotTemplate) =>
      `${day.dayStart}–${day.dayEnd}, ${day.lessonMinutes} min., pauser: ${
        day.breaks?.map((b) => `${b.start} (${b.minutes} min.)`).join(', ') || 'ingen'
      }`
    const before = current && {
      lessonMinutes: current.lessonDurationMinutes,
      dayStart: hhmm(current.dayStartTime),
      dayEnd: hhmm(current.dayEndTime),
      breaks: currentBreaks,
    }
    const after = { ...wanted, breaks }
    // Without deleteLessons the API refuses a school day that would delete lektioner.
    const run = async () => {
      await send(
        putApiV1TimeSlotTemplate({
          body: {
            lessonDurationMinutes: wanted.lessonMinutes,
            dayStartTime: wanted.dayStart,
            dayEndTime: wanted.dayEnd,
            activeDays: current?.activeDays ?? '1,2,3,4,5',
            breaks: breaks.map((b) => ({ startTime: b.start, durationMinutes: b.minutes })),
          },
        })
      )
    }
    if (!before) steps.push({ path, sign: '+', text: `Ringetider ${inWords(after)}`, run })
    else {
      const changed = inWords(before) !== inWords(after) && `${inWords(before)} → ${inWords(after)}`
      change(path, 'Ringetider', [changed], run)
    }
  }

  /** Pairs the manifest's records with the school's by name, and stops on names that don't say which one. */
  function byName<M extends { name: string }, E extends { id: string; name: string }>(
    section: string,
    noun: string,
    wanted: M[],
    existing: E[]
  ) {
    return wanted.map((item, i) => {
      const path = `${section}[${i}]`
      if (wanted.findIndex((other) => isSame(other.name, item.name)) < i) {
        problem(path, `${noun} "${item.name}" står flere gange i filen`)
      }
      const matches = existing.filter((other) => isSame(other.name, item.name))
      if (matches.length > 1)
        problem(path, `Skolen har flere med navnet "${item.name}". Omdøb en af dem først`)
      const ref: Ref = { id: matches[0]?.id, name: item.name }
      return { path, item, ref, match: matches.at(0), label: `${noun} ${item.name}` }
    })
  }

  // Lokaler
  const rooms = byName('rooms', 'Lokale', manifest.rooms ?? [], school?.rooms ?? [])
  for (const { path, item, ref, match, label } of rooms) {
    const capacity = item.capacity
    if (!match) {
      const run = async () => {
        ref.id = (await send(postApiV1Rooms({ body: { name: item.name, capacity } }))).id
      }
      steps.push({ path, sign: '+', text: label, run })
      continue
    }
    const changed = capacity !== undefined && capacity !== match.capacity
    change(
      path,
      label,
      [changed && `pladser ${match.capacity ?? 'ingen'} → ${capacity}`],
      async () => {
        const { name, description } = match
        await send(
          putApiV1RoomsById({ path: { id: match.id }, body: { name, description, capacity } })
        )
      }
    )
  }

  // Fag
  const courses = byName('courses', 'Fag', manifest.courses ?? [], school?.courses ?? [])
  for (const { path, item, ref, match, label } of courses) {
    const category = item.category
    if (!match) {
      const run = async () => {
        ref.id = (await send(postApiV1Courses({ body: { name: item.name, category } }))).id
      }
      steps.push({ path, sign: '+', text: label, run })
      continue
    }
    const before = match.categoryShares?.length
      ? match.categoryShares.map((s) => `${s.category} ${s.percent} %`).join(' + ')
      : match.category
    const changed = category !== undefined && category !== before
    change(
      path,
      label,
      [changed && `tæller som ${before ?? 'ingenting'} → ${category}`],
      async () => {
        const { name, description, color } = match
        await send(
          putApiV1CoursesById({
            path: { id: match.id },
            body: { name, description, color, category },
          })
        )
      }
    )
  }

  // Medarbejdere. Created without an invitation: the school decides when its staff get mail.
  const staff = (manifest.staff ?? []).map((item, i) => {
    const path = `staff[${i}]`
    const match = matchPerson(path, item, i)
    const ref: Ref = {
      id: match?.id,
      name: item.name,
      alias: match?.name,
      email: item.email ?? match?.email,
    }
    const label = `Medarbejder ${item.name}${item.email ? ` (${item.email})` : ''}`
    const { name, email, role } = item
    if (!match) {
      const run = async () => {
        ref.id = (await send(postApiV1Staff({ body: { name, email, role, isAdmin: false } }))).id
      }
      steps.push({ path, sign: '+', text: label, run })
      return ref
    }
    const changes = [
      !isSame(match.name, name) && `navn ${match.name} → ${name}`,
      match.role !== role && `rolle ${match.role} → ${role}`,
    ]
    change(path, label, changes, async () => {
      const { email, phone, isAdmin } = match
      await send(
        putApiV1StaffById({ path: { id: match.id }, body: { name, email, phone, role, isAdmin } })
      )
    })
    return ref
  })

  staff.forEach((ref, i) => {
    const first = staff.findIndex((other) => ref.id && other.id === ref.id)
    if (ref.id && first < i) {
      problem(
        `staff[${i}]`,
        `"${ref.name}" og "${staff[first].name}" i filen er samme medarbejder på skolen (${ref.alias}). Slet den ene, eller skriv e-mail på begge`
      )
    }
  })

  function matchPerson(path: string, item: StaffMember, index: number) {
    const inFile = manifest.staff ?? []
    const namesakes = (school?.staff ?? []).filter((s) => isSame(s.name, item.name))
    if (item.email) {
      const email = item.email
      if (inFile.findIndex((s) => isSame(s.email, email)) < index) {
        problem(path, `E-mailen ${email} står flere gange i filen`)
      }
      const match = school?.staff.find((s) => isSame(s.email, email))
      if (!match && namesakes.some((s) => !s.email)) {
        problem(
          path,
          `Skolen har allerede en "${item.name}" uden e-mail. Er det samme person, så skriv e-mailen på vedkommende i Skoleoverblikket. Ellers omdøb en af dem`
        )
      }
      return match
    }
    if (inFile.filter((s) => isSame(s.name, item.name)).length > 1) {
      problem(path, `Flere i filen hedder "${item.name}". Skriv e-mail på dem`)
    } else if (namesakes.length > 1) {
      problem(path, `Flere på skolen hedder "${item.name}". Skriv e-mailen på den rigtige`)
    }
    return namesakes.at(0)
  }

  // Klasser
  const classes = byName('classes', 'Klasse', manifest.classes ?? [], school?.classes ?? [])
  for (const { path, item, ref, match, label } of classes) {
    const gradeLevel = item.gradeLevel
    if (!match) {
      const run = async () => {
        ref.id = (await send(postApiV1Classes({ body: { name: item.name, gradeLevel } }))).id
      }
      steps.push({ path, sign: '+', text: label, run })
      continue
    }
    const changed = gradeLevel !== undefined && gradeLevel !== match.gradeLevel
    change(
      path,
      label,
      [changed && `klassetrin ${match.gradeLevel ?? 'ingen'} → ${gradeLevel}`],
      async () => {
        const { name, description } = match
        await send(
          putApiV1ClassesById({ path: { id: match.id }, body: { name, description, gradeLevel } })
        )
      }
    )
  }

  /** Who or what a skema points at: a record in the file, or one the school already has. */
  function find(path: string, noun: string, name: string, candidates: Ref[]): Ref | undefined {
    const byEmail = noun === 'Medarbejderen' && name.includes('@')
    const matches = candidates.filter((ref) =>
      byEmail ? isSame(ref.email, name) : isSame(ref.name, name) || isSame(ref.alias, name)
    )
    if (matches.length === 1) return matches[0]
    if (matches.length > 1) {
      problem(
        path,
        `Flere hedder "${name}"${noun === 'Medarbejderen' ? '. Skriv e-mailen i stedet' : ''}`
      )
    } else if (school) {
      problem(path, `${noun} "${name}" findes hverken i filen eller på skolen`)
    } else {
      warnings.push({
        path,
        text: `${noun} "${name}" står ikke i filen. plan tjekker, om skolen har den`,
      })
    }
    return undefined
  }

  // A record that is in the file counts once, not again as the school's.
  const allOf = (inFile: Ref[], atSchool: Ref[]) => {
    const known = new Set(inFile.map((ref) => ref.id))
    return [...inFile, ...atSchool.filter((ref) => !known.has(ref.id))]
  }
  const allRooms = allOf(
    rooms.map((r) => r.ref),
    school?.rooms ?? []
  )
  const allCourses = allOf(
    courses.map((c) => c.ref),
    school?.courses ?? []
  )
  const allStaff = allOf(staff, school?.staff ?? [])
  const allClasses = allOf(
    classes.map((c) => c.ref),
    school?.classes ?? []
  )

  // Skemaer, and then their lektioner
  const schemas: Plan['schemas'] = []
  const lessonSteps: Step[] = []
  const wantedSchemas = manifest.schemas ?? []
  wantedSchemas.forEach((wanted, i) => {
    const path = `schemas[${i}]`
    const label = `${wanted.class}, ${wanted.name}`
    if (
      wantedSchemas.findIndex((s) => isSame(s.class, wanted.class) && isSame(s.name, wanted.name)) <
      i
    ) {
      problem(path, `Skemaet "${label}" står flere gange i filen`)
    }
    for (const date of [wanted.startDate, wanted.endDate]) {
      if (date && !isRealDate(date)) problem(path, `${date} er ikke en dato`)
    }

    const classRef = find(path, 'Klassen', wanted.class, allClasses)
    const klasse = school?.classes.find((c) => c.id === classRef?.id)
    const matches = klasse?.schemas.filter((s) => isSame(s.name, wanted.name)) ?? []
    if (matches.length > 1)
      problem(path, `Klassen har flere skemaer med navnet "${wanted.name}". Omdøb et af dem først`)
    const match = matches.at(0)

    const startDate = wanted.startDate ?? match?.startDate ?? null
    const endDate = wanted.endDate ?? match?.endDate ?? null
    if (startDate && endDate && startDate > endDate)
      problem(path, `Skemaet slutter (${endDate}), før det starter (${startDate})`)

    const ref: Ref = { id: match?.id, name: wanted.name }
    if (classRef) {
      schemas.push({ label, classRef, ref })
      const setDates = async () => {
        const path = { classId: classRef.id!, schemaId: ref.id! }
        await send(
          putApiV1ClassesByClassIdSchemasBySchemaIdDaterange({ path, body: { startDate, endDate } })
        )
      }
      if (match) {
        const changes = [
          startDate !== (match.startDate ?? null) &&
            `start ${match.startDate ?? 'ingen'} → ${startDate}`,
          endDate !== (match.endDate ?? null) && `slut ${match.endDate ?? 'ingen'} → ${endDate}`,
        ]
        change(path, `Skema ${label}`, changes, setDates)
      } else {
        const run = async () => {
          const call = postApiV1ClassesByClassIdSchemas({
            path: { classId: classRef.id! },
            body: { name: wanted.name },
          })
          ref.id = (await send(call)).id
          if (startDate || endDate) await setDates()
        }
        steps.push({ path, sign: '+', text: `Skema ${label}`, run })
      }
    }

    planLessons({
      path,
      label,
      wanted,
      classRef,
      ref,
      match,
      ownTimeSlots: match?.timeSlots ?? klasse?.timeSlots ?? [],
    })
  })

  function planLessons({
    path,
    label,
    wanted,
    classRef,
    ref,
    match,
    ownTimeSlots,
  }: {
    path: string
    label: string
    wanted: Schema
    classRef?: Ref
    ref: Ref
    match?: School['classes'][number]['schemas'][number]
    ownTimeSlots: TimeSlotDto[]
  }) {
    // A klasse or a skema can have its own lektionstider instead of the school's.
    const grid = ownTimeSlots.some((t) => t.classId) ? startsOf(ownTimeSlots) : schoolGrid
    const startById = new Map(match?.timeSlots.map((t) => [t.id, hhmm(t.startTime)]))
    const current = new Map(
      match?.slots.map((s) => [`${s.weekday} ${startById.get(s.timeSlotId)}`, s])
    )
    // Read once the skema exists and the ringetider are saved.
    let timeSlotIds: Promise<Map<string, string>> | undefined
    const readTimeSlotIds = async () => {
      const path = { classId: classRef!.id!, schemaId: ref.id! }
      const slots = await send(getApiV1ClassesByClassIdSchemasBySchemaIdTimeSlots({ path }))
      return new Map(slots.filter((t) => !t.isBreak).map((t) => [hhmm(t.startTime), t.id]))
    }

    const cells = new Set<string>()
    wanted.slots.forEach((lesson, i) => {
      const at = `${path}.slots[${i}]`
      const cell = `${lesson.weekday} ${lesson.start}`
      const when = `${DAYS[lesson.weekday]} ${lesson.start}`
      if (cells.has(cell)) problem(at, `${label} har to lektioner ${when}`)
      cells.add(cell)
      if (grid && !grid.includes(lesson.start)) {
        problem(
          at,
          `Ingen lektion starter ${lesson.start}. Lektionerne starter ${grid.join(', ') || 'ikke: ringetiderne mangler'}`
        )
      }

      const course = find(at, 'Faget', lesson.course, allCourses)
      const room =
        lesson.room === undefined ? undefined : find(at, 'Lokalet', lesson.room, allRooms)
      const people = lesson.staff.map((name) => find(at, 'Medarbejderen', name, allStaff))
      if (
        !classRef ||
        !course ||
        (lesson.room !== undefined && !room) ||
        !people.every((p) => p !== undefined)
      )
        return

      const text = `Lektion ${label}, ${when} ${course.name}`
      const before = current.get(cell)
      current.delete(cell)
      const run = async () => {
        timeSlotIds ??= readTimeSlotIds()
        const timeSlotId = (await timeSlotIds).get(lesson.start)
        if (!timeSlotId) throw new MigrateError(`Ingen lektion starter ${lesson.start}`)
        const saved = await send(
          putApiV1ClassesByClassIdSchemasBySchemaIdSlots({
            path: { classId: classRef.id!, schemaId: ref.id! },
            body: {
              timeSlotId,
              weekday: lesson.weekday,
              courseId: course.id!,
              // What the file leaves out stays as it is.
              roomId: room ? room.id : before?.roomId,
              staffIds: people.map((p) => p.id!),
            },
          })
        )
        const removed = saved.removedSubstitutes?.map((s) => `${s.name} ${s.date}`)
        if (removed?.length) console.log(`OBS Vikarer fjernet fra ${text}: ${removed.join(', ')}`)
      }
      if (!before) {
        lessonSteps.push({ path: at, sign: '+', text, run })
        return
      }

      const names = (list: { name: string }[]) => list.map((p) => p.name).join(' + ')
      const beforeStaff = before.staff ?? []
      const sameStaff =
        beforeStaff.map((p) => p.id).join() === [...new Set(people.map((p) => p.id))].join()
      const changes = [
        before.courseId !== course.id && `fag ${before.courseName} → ${course.name}`,
        room !== undefined &&
          before.roomId !== room.id &&
          `lokale ${before.roomName ?? 'intet'} → ${room.name}`,
        !sameStaff && `personale ${names(beforeStaff)} → ${names(people)}`,
      ]
      change(at, text, changes, run, lessonSteps)

      const leavers = beforeStaff.filter((p) => !people.some((other) => other.id === p.id))
      if (leavers.length > 0) {
        warnings.push({
          path: at,
          text: `${names(leavers)} tages af ${text}. Vikarer, der dækker for vedkommende fra i dag, bliver fjernet`,
        })
      }
    })

    if (current.size > 0) {
      warnings.push({
        path,
        text: `${label} har ${current.size} lektioner på skolen, som ikke står i filen. De bliver ikke slettet`,
      })
    }
  }

  steps.push(...lessonSteps)
  warnings.push(...findConflicts(wantedSchemas, allStaff))
  return { problems, warnings, steps, schemas }
}

/**
 * People and rooms that are in two klasser at the same time. Only a warning: the school may want it, as when two
 * klasser have idræt together. A klasse follows one skema at a time, so its own skemaer are never compared.
 */
function findConflicts(schemas: Schema[], people: Ref[]): Message[] {
  const conflicts: Message[] = []
  const taken = new Map<string, { schema: Schema; path: string }[]>()
  // The same person can be written as a name in one skema and an email in another.
  const person = (name: string) => {
    const index = people.findIndex((p) =>
      [p.name, p.alias, p.email].some((known) => isSame(known, name))
    )
    return { id: `staff ${index < 0 ? nameKey(name) : index}`, name: people[index]?.name ?? name }
  }

  schemas.forEach((schema, i) => {
    schema.slots.forEach((lesson, j) => {
      const path = `schemas[${i}].slots[${j}]`
      const resources = lesson.staff.map(person)
      if (lesson.room) resources.push({ id: `room ${nameKey(lesson.room)}`, name: lesson.room })
      for (const { id, name } of resources) {
        const cell = `${id} ${lesson.weekday} ${lesson.start}`
        const others = taken.get(cell) ?? []
        const clash = others.find(
          (o) => !isSame(o.schema.class, schema.class) && overlap(o.schema, schema)
        )
        if (clash) {
          const when = `${DAYS[lesson.weekday]} ${lesson.start}`
          conflicts.push({
            path,
            text: `Konflikt: ${name} er i både ${clash.schema.class} og ${schema.class} ${when} (se ${clash.path})`,
          })
        }
        taken.set(cell, [...others, { schema, path }])
      }
    })
  })
  return conflicts
}

const overlap = (a: Schema, b: Schema) =>
  (a.startDate ?? '') <= (b.endDate ?? '9999') && (b.startDate ?? '') <= (a.endDate ?? '9999')

const isRealDate = (date: string) => {
  const parsed = new Date(`${date}T00:00:00Z`)
  return !Number.isNaN(parsed.getTime()) && parsed.toISOString().startsWith(date)
}

const startsOf = (slots: TimeSlotDto[]) =>
  slots.filter((t) => !t.isBreak).map((t) => hhmm(t.startTime))

/** When the lektioner start. The same walk through the day as TimeSlotService.GenerateSlots in the API. */
function lessonStarts(
  day: TimeSlotTemplate,
  problem: (path: string, text: string) => void
): string[] {
  day.breaks?.forEach(({ start }, i, breaks) => {
    if (breaks.findIndex((b) => b.start === start) < i) {
      problem(`timeSlotTemplate.breaks[${i}]`, `To pauser starter ${start}`)
    }
  })
  const starts: string[] = []
  const end = minutes(day.dayEnd)
  const unused = new Map((day.breaks ?? []).map((b, i) => [minutes(b.start), { ...b, i }]))
  let now = minutes(day.dayStart)
  // Past the end of the day too: the API allows pauser there, as long as they don't split a lektion.
  while (now < end || [...unused.keys()].some((start) => start >= now)) {
    const pause = unused.get(now)
    if (pause) {
      unused.delete(now)
      now += pause.minutes
      continue
    }
    if (now + day.lessonMinutes <= end) starts.push(clock(now))
    now += day.lessonMinutes
  }
  for (const { start, i } of unused.values()) {
    problem(
      `timeSlotTemplate.breaks[${i}]`,
      `Pausen ${start} starter ikke, hvor en lektion slutter`
    )
  }
  if (starts.length === 0) problem('timeSlotTemplate', 'Der er ikke plads til en eneste lektion')
  return starts
}
