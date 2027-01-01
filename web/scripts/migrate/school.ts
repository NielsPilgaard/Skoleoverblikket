import { setTimeout as sleep } from 'node:timers/promises'
import { client } from '../../src/api/generated/client.gen.ts'
import {
  getApiV1Classes,
  getApiV1ClassesByClassIdSchemas,
  getApiV1ClassesByClassIdSchemasBySchemaIdSlots,
  getApiV1ClassesByClassIdSchemasBySchemaIdTimeSlots,
  getApiV1ClassesByClassIdTimeSlots,
  getApiV1Courses,
  getApiV1Rooms,
  getApiV1SchoolsSettings,
  getApiV1Staff,
  getApiV1TimeSlots,
  getApiV1TimeSlotTemplate,
} from '../../src/api/generated/sdk.gen.ts'
import type { SchemaDto, SchemaSlotDto, TimeSlotDto } from '../../src/api/generated/types.gen.ts'
import type { Manifest } from './manifest.gen.ts'
import { isSame, MigrateError } from './manifest.ts'

const PRODUCTION = {
  app: 'https://app.skoleoverblikket.dk',
  keycloak: 'https://auth.skoleoverblikket.dk',
}
const LOCAL = { app: 'http://localhost:5173', keycloak: 'http://localhost:8080' }

type Tokens = { access_token: string; refresh_token: string; expires_in: number }

/**
 * Logs in with Keycloak's device grant: the operator approves a code in the browser. The tokens stay in this
 * process's memory. Returns who logged in, as the manifest's `school` names them.
 */
export async function login(local: boolean): Promise<string> {
  const { app, keycloak } = local ? LOCAL : PRODUCTION
  const openId = `${keycloak}/realms/Skoleoverblikket/protocol/openid-connect`
  const post = async (path: string, form: Record<string, string>) => {
    const response = await fetch(`${openId}/${path}`, {
      method: 'POST',
      body: new URLSearchParams({ client_id: 'skoleoverblikket-cli', ...form }),
    }).catch((e: Error) => {
      throw new MigrateError(`Kan ikke nå ${keycloak}: ${e.message}`)
    })
    return { ok: response.ok, body: await response.json().catch(() => ({})) }
  }

  const device = await post('auth/device', { scope: 'openid' })
  if (!device.ok) {
    throw new MigrateError(
      `Login kunne ikke startes (${device.body.error ?? 'ukendt fejl'}). Er klienten skoleoverblikket-cli slået til i Keycloak? Se docs/DEPLOYMENT.md.`
    )
  }
  const { device_code, user_code, verification_uri_complete, expires_in } = device.body
  console.log(`\nLog ind: ${verification_uri_complete}\nKode:    ${user_code}\n`)

  let interval: number = device.body.interval ?? 5
  const deadline = Date.now() + expires_in * 1000
  let tokens: Tokens | undefined
  while (!tokens) {
    await sleep(interval * 1000)
    const answer = await post('token', {
      grant_type: 'urn:ietf:params:oauth:grant-type:device_code',
      device_code,
    })
    if (answer.ok) tokens = answer.body as Tokens
    else if (answer.body.error === 'slow_down') interval += 5
    else if (answer.body.error !== 'authorization_pending' || Date.now() > deadline) {
      throw new MigrateError(`Login blev ikke godkendt (${answer.body.error ?? 'ukendt fejl'}).`)
    }
  }

  let current = tokens
  let renewAt = 0
  const keep = (next: Tokens) => {
    current = next
    renewAt = Date.now() + (next.expires_in - 30) * 1000
  }
  keep(tokens)
  client.setConfig({
    baseUrl: app,
    auth: async () => {
      if (Date.now() > renewAt) {
        const answer = await post('token', {
          grant_type: 'refresh_token',
          refresh_token: current.refresh_token,
        })
        if (!answer.ok) throw new MigrateError('Login er udløbet. Kør kommandoen igen.')
        keep(answer.body as Tokens)
      }
      return current.access_token
    },
  })

  const claims = JSON.parse(Buffer.from(tokens.access_token.split('.')[1], 'base64url').toString())
  const email: string = claims.preferred_username
  return /^support\+(.+)@skoleoverblikket\.dk$/i.exec(email)?.[1] ?? email
}

/** Waits for an API call and returns its data, or throws what the API says is wrong. */
export async function send<T>(
  call: Promise<{ data?: T; error?: unknown; response?: Response }>
): Promise<T> {
  const { data, error, response } = await call
  if (response?.ok) return data as T
  if (error instanceof MigrateError) throw error
  if (!response) throw new MigrateError(`Kan ikke nå API'et: ${(error as Error)?.message ?? error}`)

  const problem = (error ?? {}) as {
    title?: string
    detail?: string
    errors?: Record<string, string[]>
  }
  const hint = response.status === 403 ? 'Har login Administratoradgang på skolen?' : undefined
  const text = [problem.title, problem.detail, ...Object.values(problem.errors ?? {}).flat(), hint]
  throw new MigrateError(`${response.status} ${text.filter(Boolean).join(' ')}`.trim())
}

/** What a plan is compared with. Skemaer and lektionstider are only read for the klasser the file has skemaer for. */
export async function readSchool({ schemas: wanted = [] }: Manifest) {
  const settings = await send(getApiV1SchoolsSettings())
  const template = await getApiV1TimeSlotTemplate()
  const classes = []
  for (const klasse of await send(getApiV1Classes())) {
    const schemas: (SchemaDto & { timeSlots: TimeSlotDto[]; slots: SchemaSlotDto[] })[] = []
    if (!wanted.some((schema) => isSame(schema.class, klasse.name))) {
      classes.push({ ...klasse, timeSlots: [] as TimeSlotDto[], schemas })
      continue
    }
    for (const schema of await send(
      getApiV1ClassesByClassIdSchemas({ path: { classId: klasse.id } })
    )) {
      const path = { classId: klasse.id, schemaId: schema.id }
      schemas.push({
        ...schema,
        timeSlots: await send(getApiV1ClassesByClassIdSchemasBySchemaIdTimeSlots({ path })),
        slots: await send(getApiV1ClassesByClassIdSchemasBySchemaIdSlots({ path })),
      })
    }
    const timeSlots = await send(
      getApiV1ClassesByClassIdTimeSlots({ path: { classId: klasse.id } })
    )
    classes.push({ ...klasse, timeSlots, schemas })
  }
  return {
    name: settings.name,
    // 404: the school day isn't set up yet.
    template: template.response?.status === 404 ? null : await send(Promise.resolve(template)),
    timeSlots: await send(getApiV1TimeSlots()),
    rooms: await send(getApiV1Rooms()),
    courses: await send(getApiV1Courses()),
    staff: await send(getApiV1Staff()),
    classes,
  }
}

export type School = Awaited<ReturnType<typeof readSchool>>
