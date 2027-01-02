import { spawn } from 'node:child_process'
import { mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { expect, type Page, test } from '@playwright/test'
import * as XLSX from 'xlsx'
import { api } from './parents'
import { signUpSchool } from './schools'

// The migration CLI (web/scripts/migrate), run as the operator runs it. A school of its own, since it changes
// ringetider and creates klasser.
test.use({ storageState: { cookies: [], origins: [] } })

const EXAMPLE = 'scripts/migrate/fixtures/eksempelskolen.migration.json'

type Lesson = { weekday: string; course: string; staff: string[]; start: string; room?: string }
type Manifest = {
  school: string
  timeSlotTemplate: { breaks?: { start: string; minutes: number }[] }
  rooms: { name: string; capacity?: number }[]
  staff: { name: string; email?: string; role: string }[]
  classes: object[]
  schemas: { class: string; name: string; slots: Lesson[] }[]
}

let folder: string
test.beforeEach(() => {
  folder = mkdtempSync(join(tmpdir(), 'migrate-'))
})
test.afterEach(() => rmSync(folder, { recursive: true }))

const example = () => JSON.parse(readFileSync(EXAMPLE, 'utf8')) as Manifest

function save(manifest: object) {
  const file = join(folder, 'test.migration.json')
  writeFileSync(file, JSON.stringify(manifest))
  return file
}

/** Runs the CLI, and approves its login in the page's browser when there is one. */
async function migrate(args: string[], page?: Page, login?: string) {
  const cli = spawn(process.execPath, ['scripts/migrate/index.ts', ...args])
  let output = ''
  const exit = new Promise<number | null>((resolve) => cli.on('close', resolve))
  const link = new Promise<string>((resolve) => {
    for (const stream of [cli.stdout, cli.stderr]) {
      stream.setEncoding('utf8').on('data', (text: string) => {
        output += text
        const url = /Log ind: (\S+)\n/.exec(output)
        if (url) resolve(url[1])
      })
    }
  })
  const first = await Promise.race([link, exit])
  if (typeof first === 'string') {
    if (!page) throw new Error(`The CLI asked for a login: ${output}`)
    await page.goto(first)
    // The first time there is no Keycloak session yet. After that it is one click.
    const username = page.getByTestId('kc-username')
    const approve = page.locator('#kc-login')
    await username.or(approve).waitFor({ timeout: 15_000 })
    if (await username.isVisible()) {
      await username.fill(login!)
      await page.getByTestId('kc-password').fill('TestPass123!')
      await page.getByTestId('kc-login-submit').click()
    }
    await approve.click({ timeout: 15_000 })
  }
  const code = await exit
  // In the output too, so a failed assertion on it shows whether the process crashed.
  return { code, output: `${output}\n[exit ${code}]` }
}

test('sets a school up from a file, and changes nothing the second time', async ({ page }) => {
  test.setTimeout(180_000)
  await signUpSchool(page, 'E2E Flytteskole', 'e2e-migrate')
  const { email: school } = await api<{ email: string }>(page, 'GET', '/staff/me')
  const manifest = { ...example(), school }

  // Three names that must agree: the file's school, --school and the login.
  const wrongFile = await migrate(['plan', save({ ...manifest, school: 'en-anden-skole' }), '--local'], page, school)
  expect(wrongFile.code).toBe(1)
  expect(wrongFile.output).toContain('Forkert skole')
  const wrongFlag = await migrate(['apply', save(manifest), '--school', 'en-anden-skole', '--local'], page, school)
  expect(wrongFlag.code).toBe(1)
  expect(wrongFlag.output).toContain('Forkert skole')
  await page.goto('/klasser')
  expect(await api<object[]>(page, 'GET', '/classes')).toHaveLength(0)

  const plan = await migrate(['plan', save(manifest), '--local'], page, school)
  expect(plan.output).toContain(`Skole: E2E Flytteskole (${school})`)
  expect(plan.output).toContain('+ opret   Klasse Eksempel 1. klasse')
  expect(plan.code).toBe(0)

  const applied = await migrate(['apply', save(manifest), '--school', school, '--local'], page, school)
  expect(applied.output).toContain('0 oprettes, 0 rettes')
  expect(applied.output).toContain('Konflikter i Eksempel 1. klasse, Skema 2027/28: ingen')
  expect(applied.code).toBe(0)

  await page.goto('/klasser')
  const classes = await api<{ id: string; name: string }[]>(page, 'GET', '/classes')
  expect(classes).toHaveLength(3)
  const schemasOf = (name: string) => `/classes/${classes.find((c) => c.name === name)!.id}/schemas`
  const path = schemasOf('Eksempel 1. klasse')
  const [schema] = await api<{ id: string; startDate: string }[]>(page, 'GET', path)
  expect(schema.startDate).toBe('2027-08-01')
  type Slot = { weekday: string; courseName: string; roomName: string; staff: { name: string }[] }
  const readSlots = () => api<Slot[]>(page, 'GET', `${path}/${schema.id}/slots`)
  const slots = await readSlots()
  expect(slots).toHaveLength(4)
  const shared = slots.find((s) => s.staff.length === 2 && s.weekday === 'Monday')!
  expect(shared.staff.map((s) => s.name)).toEqual(['Anne Hansen', 'Camilla Friis'])
  // Staff get no mail from us.
  expect(await api<object[]>(page, 'GET', '/staff-invitations')).toHaveLength(0)

  // A changed file changes only what differs. What it leaves out stays, a lektion included.
  const changed = { ...manifest, rooms: [{ name: 'Eksempel 12', capacity: 30 }] }
  changed.schemas = structuredClone(manifest.schemas)
  changed.timeSlotTemplate = { ...manifest.timeSlotTemplate, breaks: undefined }
  changed.schemas[0].slots.pop()
  changed.schemas[0].slots[0].course = 'Matematik'
  delete changed.schemas[0].slots[0].room
  const again = await migrate(['plan', save(changed), '--local'], page, school)
  expect(again.output).toContain('0 oprettes, 2 rettes')
  expect(again.output).toContain('pladser 24 → 30')
  expect(again.output).toContain('fag Dansk → Matematik')
  expect(again.output).toContain('1 lektioner på skolen, som ikke står i filen')
  const reapplied = await migrate(['apply', save(changed), '--school', school, '--local'], page, school)
  expect(reapplied.code, reapplied.output).toBe(0)
  await page.goto('/klasser')
  expect((await api<{ breaks: object[] }>(page, 'GET', '/time-slot-template')).breaks).toHaveLength(2)
  const after = await readSlots()
  expect(after).toHaveLength(4)
  expect(after.find((s) => s.courseName === 'Matematik' && s.weekday === 'Monday')!.roomName).toBe('Eksempel 12')

  // New ringetider that would delete lektioner: the API refuses, and the CLI says where in the file it stopped.
  const timeSlotTemplate = { lessonMinutes: 60, dayStart: '08:30', dayEnd: '13:30', breaks: [] }
  const losing = save({ ...manifest, timeSlotTemplate, schemas: [] })
  const stopped = await migrate(['apply', losing, '--school', school, '--local'], page, school)
  expect(stopped.code).toBe(1)
  expect(stopped.output).toContain('timeSlotTemplate: Ringetider')
  expect(stopped.output).toContain('409')
  await page.goto('/klasser')
  expect(await readSlots()).toHaveLength(4)

  // Someone already at the school without an email could be the same person, so the operator decides. And a name
  // that neither the file nor the school has.
  const unclear = structuredClone(manifest)
  unclear.staff.find((s) => s.name === 'Bo Lund')!.email = 'bo@eksempelskolen.dk'
  unclear.schemas[0].slots[0].course = 'Alkymi'
  // Anne twice: by her name, and by her email under another name. And someone else takes one of her lektioner.
  const { email: anne } = unclear.staff[0]
  delete unclear.staff[0].email
  unclear.staff.push({ name: 'Anne B', email: anne, role: 'Teacher' })
  unclear.schemas[0].slots[1].staff = ['Dorthe Holm']
  const refused = await migrate(['apply', save(unclear), '--school', school, '--local'], page, school)
  expect(refused.code).toBe(1)
  expect(refused.output).toContain('Skolen har allerede en "Bo Lund" uden e-mail')
  expect(refused.output).toContain('"Anne B" og "Anne Hansen" i filen er samme medarbejder på skolen')
  expect(refused.output).toContain('Vikarer, der dækker for vedkommende fra i dag, bliver fjernet')
  expect(refused.output).toContain('schemas[0].slots[0]: Faget "Alkymi" findes hverken i filen eller på skolen')
})

test('validate finds what is wrong in the file without logging in', async () => {
  const check = async (edit: (m: Manifest) => void) => {
    const manifest = example()
    edit(manifest)
    return migrate(['validate', save(manifest)])
  }
  const rejects = async (edit: (m: Manifest) => void, message: string) => {
    const { code, output } = await check(edit)
    expect(output).toContain(message)
    expect(code).toBe(1)
  }

  expect((await check(() => {})).code).toBe(0)
  // No room for anything about children, or fields we don't know.
  await rejects((m) => Object.assign(m, { students: [] }), '"students" kendes ikke')
  await rejects((m) => Object.assign(m.staff[0], { cpr: '010170-1234' }), 'staff[0]: feltet "cpr" kendes ikke')
  await rejects((m) => m.staff.push({ name: 'bo lund', role: 'Teacher' }), 'Flere i filen hedder "Bo Lund"')
  await rejects((m) => m.staff.push({ ...m.staff[0], name: 'Anne B' }), 'står flere gange i filen')
  await rejects((m) => m.staff.push({ name: 'Anne Hansen', email: 'a2@e.dk', role: 'Aide' }), 'Skriv e-mailen i stedet')
  await rejects((m) => m.rooms.push({ name: 'eksempel 12' }), 'Lokale "eksempel 12" står flere gange')
  await rejects((m) => m.schemas[0].slots.push(m.schemas[0].slots[0]), 'har to lektioner mandag 08:00')
  await rejects((m) => (m.schemas[0].slots[0].start = '08:10'), 'Ingen lektion starter 08:10')

  await rejects((m) => m.timeSlotTemplate.breaks!.push({ start: '09:30', minutes: 5 }), 'To pauser starter 09:30')
  await rejects((m) => m.timeSlotTemplate.breaks!.push({ start: '08:10', minutes: 5 }), 'Pausen 08:10 starter ikke')
  // The API keeps a pause at the end of a shorter day, so the plan can't stop on it.
  const shortDay = await check((m) => {
    Object.assign(m.timeSlotTemplate, { dayStart: '08:00', dayEnd: '09:30', lessonMinutes: 45, breaks: [{ start: '09:30', minutes: 20 }] })
    for (const schema of m.schemas) schema.slots = schema.slots.filter((s) => s.start === '08:00')
  })
  expect(shortDay.code, shortDay.output).toBe(0)
  // An @ only means an email for people.
  const lab = await check((m) => {
    m.rooms.push({ name: 'Lab@Øst' })
    m.schemas[0].slots[0].room = 'Lab@Øst'
  })
  expect(lab.code, lab.output).toBe(0)
  expect(lab.output).not.toContain('står ikke i filen')

  // A double booking is only a warning: real schools share lektioner between klasser.
  const clash = await check((m) => (m.schemas[1].slots[0].staff = ['Anne Hansen']))
  expect(clash.output).toContain('Konflikt: Anne Hansen er i både Eksempel 1. klasse og Eksempel 2. klasse mandag 08:00')
  expect(clash.code).toBe(0)
})

test('files inside a git repo are refused, except the made-up example', async () => {
  expect((await migrate(['validate', EXAMPLE])).code).toBe(0)
  const inRepo = 'scripts/migrate/fixtures/e2e-guard.migration.json'
  writeFileSync(inRepo, JSON.stringify(example()))
  try {
    const refused = await migrate(['validate', inRepo])
    expect(refused.output).toContain('ligger i et git-repo')
    expect(refused.code).toBe(1)
  } finally {
    rmSync(inRepo)
  }

  // A link to a file that doesn't exist yet would create it in the repo.
  const link = join(folder, 'link.migration.json')
  symlinkSync(resolve('scripts/migrate/fixtures/not-there.json'), link, 'junction')
  const linked = await migrate(['from-xlsx', join(folder, 'ind.xlsx'), link])
  expect(linked.output).toContain('er et link til en fil, der ikke findes')
})

test('the Excel template becomes a file without its example rows', async () => {
  const sheet = join(folder, 'skabelon.xlsx')
  const output = join(folder, 'ud.migration.json')
  await migrate(['template', sheet])
  const fill = (rows: Record<string, (string | number)[][]>, date1904 = false) => {
    const book = XLSX.read(readFileSync(sheet))
    book.Workbook = { ...book.Workbook, WBProps: { date1904 } }
    for (const [name, values] of Object.entries(rows)) XLSX.utils.sheet_add_aoa(book.Sheets[name], values, { origin: -1 })
    writeFileSync(join(folder, 'ind.xlsx'), XLSX.write(book, { type: 'buffer', bookType: 'xlsx' }) as Buffer)
    return migrate(['from-xlsx', join(folder, 'ind.xlsx'), output])
  }
  const lesson = ['3A', 'Skema', 'Mandag', 8.45, 'Idræt', 'Anne; Bo Lund', '']
  const filled = {
    Skole: [['testskolen', 'Excel', '']],
    // Times as Excel stores them: a fraction of a day, and a number that looks like one.
    Ringetider: [['Skoledag', 8 / 24, '14:00', 45], ['Pause', 9.3, '', 20]],
    Fag: [['Idræt', 'idræt']],
    Medarbejdere: [['Anne', 'anne@testskolen.dk', 'lærer'], ['Bo Lund', '', 'Pædagog']],
    Klasser: [['3A', 3]],
    Skemaer: [['3A', 'Skema', 46600, '30-06-2028']],
    Lektioner: [lesson],
  }

  expect((await fill(filled)).code).toBe(0)
  expect(JSON.parse(readFileSync(output, 'utf8'))).toEqual({
    school: 'testskolen',
    sourceSystem: 'Excel',
    timeSlotTemplate: { lessonMinutes: 45, dayStart: '08:00', dayEnd: '14:00', breaks: [{ start: '09:30', minutes: 20 }] },
    rooms: [],
    courses: [{ name: 'Idræt', category: 'Idraet' }],
    staff: [
      { name: 'Anne', email: 'anne@testskolen.dk', role: 'Teacher' },
      { name: 'Bo Lund', role: 'Aide' },
    ],
    classes: [{ name: '3A', gradeLevel: 3 }],
    schemas: [
      {
        class: '3A',
        name: 'Skema',
        startDate: '2027-08-01',
        endDate: '2028-06-30',
        slots: [{ weekday: 'Monday', start: '08:45', course: 'Idræt', staff: ['Anne', 'Bo Lund'] }],
      },
    ],
  })
  expect((await migrate(['validate', output])).code).toBe(0)

  // Names that only differ in punctuation are two skemaer, no pauser means the school's stay, and a file that
  // counts dates from 1904 gives the same dates.
  const similar = {
    ...filled,
    Ringetider: filled.Ringetider.slice(0, 1),
    Skemaer: [['3A', 'Uge 1-2', 46600 - 1462, ''], ['3A', 'Uge 12', '', '']],
    Lektioner: [['3A', 'Uge 12', 'Mandag', '8', 'Idræt', 'Anne', '']],
  }
  expect((await fill(similar, true)).code).toBe(0)
  const result = JSON.parse(readFileSync(output, 'utf8'))
  expect(result.timeSlotTemplate).not.toHaveProperty('breaks')
  expect(result.schemas[0]).toMatchObject({ name: 'Uge 1-2', startDate: '2027-08-01', slots: [] })
  expect(result.schemas[1].slots).toHaveLength(1)

  const wrong = await fill({ ...filled, Lektioner: [['3A', 'Skema', 'Lørdag', '8', 'Idræt', 'Anne', '']] })
  expect(wrong.output).toContain('"Lørdag" er ikke en ugedag')
  expect(wrong.code).toBe(1)
})
