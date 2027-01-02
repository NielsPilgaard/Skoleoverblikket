import { existsSync, lstatSync, readFileSync, realpathSync } from 'node:fs'
import { basename, dirname, join, resolve } from 'node:path'
import { Ajv, type ErrorObject } from 'ajv'
import type { Manifest } from './manifest.gen.ts'
import schema from './manifest.schema.json' with { type: 'json' }

/** An expected failure, shown to the operator without a stack trace. */
export class MigrateError extends Error {}

/** The same names as the API's own imports: only case and surrounding spaces may differ. */
export const isSame = (a: string | null | undefined, b: string) => nameKey(a ?? '') === nameKey(b)
export const nameKey = (text: string) => text.trim().toLowerCase()

const EXAMPLE = join(import.meta.dirname, 'fixtures', 'eksempelskolen.migration.json')

/**
 * Keeps schools' data out of git: only the made-up example may be inside a git working tree. Follows links, so a
 * link outside the repo to a file inside it is refused too.
 */
export function assertOutsideGit(file: string) {
  const path = resolve(file)
  if (!existsSync(path) && lstatSync(path, { throwIfNoEntry: false })?.isSymbolicLink()) {
    throw new MigrateError(`${path} er et link til en fil, der ikke findes`)
  }
  const real = existsSync(path)
    ? realpathSync.native(path)
    : join(realpathSync.native(dirname(path)), basename(path))
  if (real === realpathSync.native(EXAMPLE)) return

  for (let folder = dirname(real); ; folder = dirname(folder)) {
    if (existsSync(join(folder, '.git'))) {
      throw new MigrateError(
        `${real} ligger i et git-repo (${folder}). Skolers data hører til i ~/skoleoverblikket-migrations/<slug>/.`
      )
    }
    if (folder === dirname(folder)) return
  }
}

/** Reads the file and checks it against the JSON Schema. */
export function readManifest(file: string): Manifest {
  assertOutsideGit(file)
  let content: unknown
  try {
    content = JSON.parse(readFileSync(file, 'utf8').replace(/^\uFEFF/, ''))
  } catch (e) {
    throw new MigrateError(`${file} er ikke gyldig JSON: ${(e as Error).message}`)
  }

  const validate = new Ajv({ allErrors: true }).compile<Manifest>(schema)
  if (validate(content)) return content
  throw new MigrateError(
    `Filen følger ikke formatet:\n${validate.errors!.map((e) => `  ${explain(e)}`).join('\n')}`
  )
}

function explain({ instancePath, keyword, params, message }: ErrorObject): string {
  // /schemas/3/slots/17 → schemas[3].slots[17]
  const path =
    instancePath
      .replace(/\/(\d+)/g, '[$1]')
      .replace(/\//g, '.')
      .slice(1) || 'filen'
  switch (keyword) {
    case 'additionalProperties':
      return `${path}: feltet "${params.additionalProperty}" kendes ikke`
    case 'required':
      return `${path}: "${params.missingProperty}" mangler`
    case 'enum':
      return `${path}: skal være en af ${params.allowedValues.join(', ')}`
    default:
      return `${path}: ${message}`
  }
}
