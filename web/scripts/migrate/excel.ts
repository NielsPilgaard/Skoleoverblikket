import { readFileSync, writeFileSync } from 'node:fs'
import * as XLSX from 'xlsx'
import { MigrateError, nameKey } from './manifest.ts'
import type { Category, Manifest, Schema, Slot, StaffRole, Weekday } from './manifest.gen.ts'
import schema from './manifest.schema.json' with { type: 'json' }

/**
 * One sheet per section, each with an example row. A row whose first cell starts with "Eksempel" is skipped, so
 * a forgotten example never ends up at a school.
 */
const SHEETS = {
  Skole: {
    columns: ['Skole (fra support+…@)', 'Kommer fra', 'Noter'],
    example: ['Eksempel: laerkely-friskole', 'Excel', 'Skemaet gælder fra august'],
  },
  Ringetider: {
    columns: ['Type', 'Start', 'Slut', 'Minutter'],
    example: [
      'Eksempel: Skoledag (minutter pr. lektion) eller Pause (minutter i alt)',
      '08:00',
      '14:00',
      45,
    ],
  },
  Lokaler: { columns: ['Lokale', 'Pladser'], example: ['Eksempel: Lokale 12', 24] },
  Fag: { columns: ['Fag', 'Tæller som'], example: ['Eksempel: Natur/teknologi', 'Naturfag'] },
  Medarbejdere: {
    columns: ['Navn', 'E-mail', 'Rolle'],
    example: ['Eksempel: Anne Hansen', 'anne@eksempelskolen.dk', 'Lærer, Pædagog eller Vikar'],
  },
  Klasser: { columns: ['Klasse', 'Klassetrin'], example: ['Eksempel: 3. klasse', 3] },
  Skemaer: {
    columns: ['Klasse', 'Skema', 'Fra', 'Til'],
    example: ['Eksempel: 3. klasse', 'Skema 2027/28', '01-08-2027', '30-06-2028'],
  },
  Lektioner: {
    columns: ['Klasse', 'Skema', 'Ugedag', 'Start', 'Fag', 'Personale (adskil med ;)', 'Lokale'],
    example: [
      'Eksempel: 3. klasse',
      'Skema 2027/28',
      'Mandag',
      '08:00',
      'Dansk',
      'Anne Hansen; Bo Lund',
      'Lokale 12',
    ],
  },
} satisfies Record<string, { columns: string[]; example: (string | number)[] }>

type Cell = string | number | boolean
type Row = { where: string; cells: Cell[] }

export function writeTemplate(file: string) {
  const book = XLSX.utils.book_new()
  for (const [name, { columns, example }] of Object.entries(SHEETS)) {
    const sheet = XLSX.utils.aoa_to_sheet([columns, example])
    sheet['!cols'] = columns.map((column, i) => ({
      wch: Math.min(40, Math.max(14, column.length, String(example[i]).length) + 2),
    }))
    XLSX.utils.book_append_sheet(book, sheet, name)
  }
  writeFileSync(file, XLSX.write(book, { type: 'buffer', bookType: 'xlsx' }))
}

/** Turns a filled-in template into a manifest, or throws with every cell that can't be read. */
export function readExcel(file: string): Manifest {
  const book = XLSX.read(readFileSync(file))
  const problems: string[] = []
  const date = dateReader(book.Workbook?.WBProps?.date1904 ?? false)

  /** Reads a cell, and notes it as a problem when `parse` can't. Empty cells are undefined. */
  const read = <T>(
    { where, cells }: Row,
    index: number,
    what: string,
    parse: (cell: Cell) => T | undefined
  ) => {
    const cell = cells[index] ?? ''
    if (String(cell).trim() === '') return undefined
    const value = parse(cell)
    if (value === undefined) problems.push(`${where}: "${cell}" er ikke ${what}`)
    return value
  }
  /** The same for a cell that must be filled in. The value is only used when there are no problems. */
  const need = <T>(row: Row, index: number, what: string, parse: (cell: Cell) => T | undefined) => {
    if (String(row.cells[index] ?? '').trim() === '') problems.push(`${row.where}: ${what} mangler`)
    return read(row, index, what, parse) as T
  }

  const rows = (name: keyof typeof SHEETS): Row[] => {
    const sheet = book.Sheets[name]
    if (!sheet) {
      problems.push(`Arket "${name}" mangler`)
      return []
    }
    const [header = [], ...body] = XLSX.utils.sheet_to_json<Cell[]>(sheet, {
      header: 1,
      defval: '',
      blankrows: true,
    })
    const columns: string[] = SHEETS[name].columns
    if (
      columns.some((column, i) => header[i] !== column) ||
      header.slice(columns.length).some(Boolean)
    ) {
      problems.push(`Arket "${name}" skal have kolonnerne ${columns.join(' | ')}`)
      return []
    }
    return body
      .map((cells, i) => ({ where: `${name}, række ${i + 2}`, cells }))
      .filter(
        ({ cells }) =>
          cells.some((c) => String(c).trim()) && !String(cells[0]).startsWith('Eksempel')
      )
  }

  const unknown = book.SheetNames.filter((name) => !(name in SHEETS))
  if (unknown.length > 0) console.log(`Læser ikke arkene: ${unknown.join(', ')}`)

  const [school, ...moreSchools] = rows('Skole')
  if (!school) problems.push('Arket "Skole" skal have en række')
  if (moreSchools.length > 0) problems.push('Arket "Skole" må kun have én række')
  const manifest: Manifest = {
    school: school ? need(school, 0, 'skolen', text) : '',
    sourceSystem: school && read(school, 1, 'tekst', text),
    notes: school && read(school, 2, 'tekst', text),
  }

  const day = rows('Ringetider')
  const isBreak = (row: Row) => normal(row.cells[0]) === 'pause'
  const schoolDays = day.filter((row) => !isBreak(row))
  if (schoolDays.some((row) => normal(row.cells[0]) !== 'skoledag')) {
    problems.push('Ringetider: Type skal være Skoledag eller Pause')
  }
  if (schoolDays.length > 1 || (day.length > 0 && schoolDays.length === 0)) {
    problems.push('Ringetider skal have én række med Skoledag')
  } else if (schoolDays.length === 1) {
    const breaks = day.filter(isBreak).map((row) => ({
      start: need(row, 1, 'et klokkeslæt', time),
      minutes: need(row, 3, 'et helt antal minutter', whole),
    }))
    manifest.timeSlotTemplate = {
      lessonMinutes: need(schoolDays[0], 3, 'et helt antal minutter', whole),
      dayStart: need(schoolDays[0], 1, 'et klokkeslæt', time),
      dayEnd: need(schoolDays[0], 2, 'et klokkeslæt', time),
      // None listed means the school's own are left alone.
      breaks: breaks.length > 0 ? breaks : undefined,
    }
  }

  manifest.rooms = rows('Lokaler').map((row) => ({
    name: need(row, 0, 'navn', text),
    capacity: read(row, 1, 'et helt tal', whole),
  }))
  manifest.courses = rows('Fag').map((row) => ({
    name: need(row, 0, 'navn', text),
    category: read(row, 1, `en af ${CATEGORIES.join(', ')}`, (cell) =>
      CATEGORIES.find((c) => normal(c) === normal(cell))
    ),
  }))
  manifest.staff = rows('Medarbejdere').map((row) => ({
    name: need(row, 0, 'navn', text),
    email: read(row, 1, 'en e-mail', text),
    role: need(row, 2, 'rollen Lærer, Pædagog eller Vikar', (cell) => ROLES[normal(cell)]),
  }))
  manifest.classes = rows('Klasser').map((row) => ({
    name: need(row, 0, 'navn', text),
    gradeLevel: read(row, 1, 'et helt tal', whole),
  }))

  const schemas = new Map<string, Schema>()
  // Exact, unlike the other cells: "Uge 1-2" and "Uge 12" are two skemaer.
  const schemaKey = ({ cells }: Row) =>
    JSON.stringify([cells[0], cells[1]].map((c) => nameKey(String(c))))
  for (const row of rows('Skemaer')) {
    if (schemas.has(schemaKey(row))) problems.push(`${row.where}: skemaet står flere gange`)
    schemas.set(schemaKey(row), {
      class: need(row, 0, 'klasse', text),
      name: need(row, 1, 'skema', text),
      startDate: read(row, 2, 'en dato', date),
      endDate: read(row, 3, 'en dato', date),
      slots: [],
    })
  }
  for (const row of rows('Lektioner')) {
    const lesson: Slot = {
      weekday: need(row, 2, 'en ugedag fra mandag til fredag', (cell) => WEEKDAYS[normal(cell)]),
      start: need(row, 3, 'et klokkeslæt', time),
      course: need(row, 4, 'fag', text),
      staff: need(row, 5, 'personale', names),
      room: read(row, 6, 'et lokale', text),
    }
    const slots = schemas.get(schemaKey(row))?.slots
    if (!slots)
      problems.push(
        `${row.where}: skemaet "${row.cells[0]}, ${row.cells[1]}" står ikke i arket Skemaer`
      )
    slots?.push(lesson)
  }
  manifest.schemas = [...schemas.values()]

  if (problems.length > 0) {
    throw new MigrateError(
      `Regnearket kan ikke læses:\n${problems.map((p) => `  ${p}`).join('\n')}`
    )
  }
  return manifest
}

/** "Idræt" and "Idraet" are the same, and so are "Håndværk og design" and "HaandvaerkOgDesign". */
const normal = (cell: Cell | undefined) =>
  String(cell ?? '')
    .toLowerCase()
    .replaceAll('æ', 'ae')
    .replaceAll('ø', 'oe')
    .replaceAll('å', 'aa')
    .replace(/[^a-z0-9]/g, '')

const CATEGORIES = schema.definitions.category.enum as Category[]
const ROLES: Record<string, StaffRole | undefined> = {
  laerer: 'Teacher',
  paedagog: 'Aide',
  vikar: 'Substitute',
}
const WEEKDAYS: Record<string, Weekday | undefined> = {
  mandag: 'Monday',
  tirsdag: 'Tuesday',
  onsdag: 'Wednesday',
  torsdag: 'Thursday',
  fredag: 'Friday',
}

const text = (cell: Cell) => String(cell).trim()
const names = (cell: Cell) => {
  const list = String(cell)
    .split(/[;\n]/)
    .map((name) => name.trim())
    .filter(Boolean)
  return list.length > 0 ? list : undefined
}
const whole = (cell: Cell) => (Number.isInteger(Number(cell)) ? Number(cell) : undefined)

/** Excel stores 8:15 as a fraction of a day, and keeps 8.15 and 8 as the numbers they look like. */
function time(cell: Cell): string | undefined {
  if (typeof cell === 'number' && cell < 1) {
    const total = Math.round(cell * 24 * 60)
    return toTime(Math.floor(total / 60), total % 60)
  }
  const written =
    typeof cell === 'number' && !Number.isInteger(cell) ? cell.toFixed(2) : String(cell).trim()
  const match = /^(\d{1,2})(?:[.:](\d{2}))?$/.exec(written)
  return match ? toTime(Number(match[1]), Number(match[2] ?? 0)) : undefined
}
const toTime = (hours: number, minutes: number) =>
  hours < 24 && minutes < 60 ? `${pad(hours)}:${pad(minutes)}` : undefined

/**
 * Excel stores a date as a day number, counted from 1900 or, in some files from a Mac, from 1904. Typed as text it
 * is Danish, or already YYYY-MM-DD.
 */
const dateReader =
  (date1904: boolean) =>
  (cell: Cell): string | undefined => {
    if (typeof cell === 'number') {
      const parsed = XLSX.SSF.parse_date_code(cell, { date1904 })
      return parsed ? `${parsed.y}-${pad(parsed.m)}-${pad(parsed.d)}` : undefined
    }
    const written = String(cell).trim()
    if (/^\d{4}-\d{2}-\d{2}$/.test(written)) return written
    const match = /^(\d{1,2})[-./](\d{1,2})[-./](\d{4})$/.exec(written)
    return match ? `${match[3]}-${pad(Number(match[2]))}-${pad(Number(match[1]))}` : undefined
  }
const pad = (n: number) => String(n).padStart(2, '0')
