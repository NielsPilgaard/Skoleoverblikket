/**
 * Sets a school up from one migration.json (docs/MIGRATION_HELP.md): npm run migrate -- <command>.
 * It uses only the normal admin API, as our login at the school, and never deletes anything.
 */
import { existsSync, writeFileSync } from 'node:fs'
import { parseArgs } from 'node:util'
import { getApiV1ClassesByClassIdSchemasBySchemaIdConflicts } from '../../src/api/generated/sdk.gen.ts'
import { readExcel, writeTemplate } from './excel.ts'
import { assertOutsideGit, isSame, MigrateError, readManifest } from './manifest.ts'
import type { Manifest, Weekday } from './manifest.gen.ts'
import { DAYS, makePlan, type Message, type Plan } from './plan.ts'
import { login, readSchool, type School, send } from './school.ts'

const USAGE = `Brug: npm run migrate -- <kommando>

  template <ud.xlsx>                        Skriver en Excel-skabelon
  from-xlsx <ind.xlsx> <ud.migration.json>  Laver skabelonen om til en migration.json
  validate <fil> [--login]                  Tjekker filen. Med --login også mod skolen
  plan <fil>                                Viser, hvad apply vil ændre
  apply <fil> --school <slug>               Opretter og retter det, plan viser

  --local                                   Brug den lokale Aspire i stedet for produktion`

async function main() {
  const { values, positionals } = parseArgs({
    allowPositionals: true,
    options: {
      local: { type: 'boolean', default: false },
      login: { type: 'boolean', default: false },
      school: { type: 'string' },
    },
  })
  const [command, file, output] = positionals
  const arity = { template: 2, 'from-xlsx': 3, validate: 2, plan: 2, apply: 2 }[command]
  if (arity !== positionals.length) throw new MigrateError(USAGE)

  if (command === 'template') {
    if (existsSync(file)) throw new MigrateError(`${file} findes allerede`)
    writeTemplate(file)
    console.log(`Skrev ${file}`)
    return
  }

  if (command === 'from-xlsx') {
    // .gitignore knows the name, if the guard should ever fail.
    if (!output.endsWith('.migration.json'))
      throw new MigrateError('Filen skal hedde noget med .migration.json')
    assertOutsideGit(file)
    assertOutsideGit(output)
    const manifest = readExcel(file)
    writeFileSync(output, `${JSON.stringify(manifest, null, 2)}\n`)
    console.log(`Skrev ${output}: ${summary(manifest)}\nKør nu validate på den.`)
    return
  }

  const manifest = readManifest(file)
  if (command === 'validate' && !values.login) {
    report(makePlan(manifest, null))
    console.log(`Filen er i orden: ${summary(manifest)}`)
    return
  }
  if (command === 'apply' && !values.school) {
    throw new MigrateError('apply kræver --school <slug>, så den rigtige skole bliver ændret')
  }

  const who = await login(values.local)
  const school = await readSchool(manifest)
  console.log(`Skole: ${school.name} (${who})`)
  if (
    !isSame(who, manifest.school) ||
    (command === 'apply' && !isSame(values.school, manifest.school))
  ) {
    const asked = command === 'apply' ? `, og --school er "${values.school}"` : ''
    throw new MigrateError(
      `Forkert skole. Login er "${who}", filen er til "${manifest.school}"${asked}. Intet er ændret.`
    )
  }

  const plan = makePlan(manifest, school)
  report(plan)
  if (command === 'validate') {
    console.log(`Filen er i orden: ${summary(manifest)}`)
  } else if (command === 'plan') {
    for (const step of plan.steps) console.log(`${SIGNS[step.sign]} ${step.text}`)
    console.log(`\nFilen: ${summary(manifest)}\nPlan: ${count(plan)}`)
  } else {
    await apply(manifest, plan)
  }
}

const SIGNS = { '+': '+ opret  ', '~': '~ ret    ', '=': '= uændret' }

async function apply(manifest: Manifest, plan: Plan) {
  const steps = plan.steps.filter((step) => step.run)
  for (const [i, step] of steps.entries()) {
    try {
      await step.run!()
      console.log(`[${i + 1}/${steps.length}] ${SIGNS[step.sign]} ${step.text}`)
    } catch (e) {
      if (!(e instanceof MigrateError)) throw e
      throw new MigrateError(
        `${step.path}: ${step.text}\n  ${e.message}\nStoppede efter ${i} af ${steps.length}. Ret fejlen, og kør apply igen: det, der er gjort, bliver ikke gjort igen.`
      )
    }
  }

  const school: School = await readSchool(manifest)
  const after = makePlan(manifest, school)
  report({ ...after, warnings: [] })
  const left = after.steps.filter((step) => step.sign !== '=')
  if (left.length > 0) {
    throw new MigrateError(
      `Der er stadig forskelle:\n${left.map((s) => `  ${SIGNS[s.sign]} ${s.text}`).join('\n')}`
    )
  }
  console.log(`\nFærdig. Plan: ${count(after)}`)

  for (const { label, classRef, ref } of after.schemas) {
    const path = { classId: classRef.id!, schemaId: ref.id! }
    const conflicts = await send(getApiV1ClassesByClassIdSchemasBySchemaIdConflicts({ path }))
    console.log(`Konflikter i ${label}: ${conflicts.length || 'ingen'}`)
    for (const c of conflicts) {
      const time = `${c.startTime.slice(0, 5)}–${c.endTime.slice(0, 5)}`
      console.log(
        `  ${c.resourceName}, ${DAYS[c.weekday as Weekday]} ${time}: ${c.slotACourseName} (${c.slotAClassName}) og ${c.slotBCourseName} (${c.slotBClassName})`
      )
    }
  }
}

/** Prints the warnings, and stops if there are problems. */
function report({ problems, warnings }: Pick<Plan, 'problems' | 'warnings'>) {
  for (const line of grouped(warnings)) console.log(`OBS ${line}`)
  if (problems.length > 0) {
    throw new MigrateError(
      `Filen skal rettes:\n${grouped(problems)
        .map((line) => `  ${line}`)
        .join('\n')}`
    )
  }
}

/** One line per text: a missing fag is missing in many lektioner. */
function grouped(messages: Message[]): string[] {
  const paths = Map.groupBy(messages, (m) => m.text)
  return [...paths].map(
    ([text, [first, ...rest]]) =>
      `${first.path}${rest.length > 0 ? ` og ${rest.length} andre steder` : ''}: ${text}`
  )
}

function summary({ rooms = [], courses = [], staff = [], classes = [], schemas = [] }: Manifest) {
  const lessons = schemas.reduce((sum, schema) => sum + schema.slots.length, 0)
  return `${classes.length} klasser, ${staff.length} medarbejdere, ${courses.length} fag, ${rooms.length} lokaler, ${schemas.length} skemaer, ${lessons} lektioner`
}

function count({ steps }: Plan) {
  const of = (sign: string) => steps.filter((step) => step.sign === sign).length
  return `${of('+')} oprettes, ${of('~')} rettes, ${of('=')} uændret`
}

// Awaited, so Node fails loudly if it ever runs out of work before main is done.
await main().catch((e) => {
  const expected = e instanceof MigrateError || e?.code?.startsWith?.('ERR_PARSE_ARGS')
  console.error(expected ? e.message : e)
  process.exitCode = 1
})
