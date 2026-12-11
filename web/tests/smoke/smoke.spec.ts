import { expect, test } from '@playwright/test'

// Runs against production as the admin of "Smoketest Friskole" (a school with only fake
// data). Read-only: it never clicks anything that saves.
const user = process.env.SMOKE_USER
const password = process.env.SMOKE_PASSWORD

test("admin logs in, opens a klasse's ugeplan, and logs out", async ({ page }) => {
  if (!user || !password) throw new Error('SMOKE_USER and SMOKE_PASSWORD must be set')

  // Screenshots and traces are off (public logs), so collect enough text to tell where login stops.
  // Paths only: query strings and fragments can hold codes and tokens.
  const clues: string[] = []
  const where = (u: string) => {
    const url = new URL(u)
    return url.host + url.pathname
  }
  page.on('console', (m) => {
    if (m.type() === 'error')
      clues.push(`console: ${m.text().replace(/[?#]\S*/g, '').slice(0, 200)}`)
  })
  page.on('pageerror', (e) => clues.push(`pageerror: ${e.message.slice(0, 200)}`))
  page.on('response', (r) => {
    if (r.status() >= 400) clues.push(`HTTP ${r.status()} ${where(r.url())}`)
  })
  page.on('requestfailed', (r) => clues.push(`failed ${where(r.url())}: ${r.failure()?.errorText}`))

  await page.goto('/login')
  // Keycloak's own login page, so its field ids rather than data-testid.
  await page.waitForURL(/\/realms\/Skoleoverblikket\//, { timeout: 30_000 })
  await page.locator('#username').fill(user)
  await page.locator('#password').fill(password)
  await page.getByRole('button', { name: /log ind|sign in/i }).click()

  try {
    await expect(page.getByTestId('admin-dashboard')).toBeVisible({ timeout: 30_000 })
  } catch (err) {
    const text = await page
      .locator('body')
      .innerText()
      .catch(() => '')
    console.log(
      [
        `Stuck at ${where(page.url())}, title "${await page.title()}"`,
        `Page text: ${text.replace(/\s+/g, ' ').slice(0, 300)}`,
        ...clues,
      ].join('\n')
    )
    throw err
  }

  // Opens klasser one at a time until one has a schema, so it doesn't matter which klasse the
  // smoke school keeps its schema on.
  await page.goto('/klasser')
  const expandButtons = page.locator('[data-testid^="class-expand-"]')
  await expect(expandButtons.first()).toBeVisible({ timeout: 20_000 })
  const ugeplanButton = page.locator('[data-testid^="class-ugeplan-"]').first()
  for (const expand of await expandButtons.all()) {
    await expand.click()
    // A klasse's schemas load after it expands, so wait a little before trying the next one.
    const hasSchema = await ugeplanButton
      .waitFor({ state: 'visible', timeout: 5_000 })
      .then(() => true)
      .catch(() => false)
    if (hasSchema) break
  }
  // The ugeplan button's test id carries the klasse's and the schema's id.
  const ugeplanTestId = (await ugeplanButton.getAttribute('data-testid'))!
  const ids = ugeplanTestId.slice('class-ugeplan-'.length)
  const classId = ids.slice(0, 36)
  const schemaId = ids.slice(37)
  await ugeplanButton.click()
  await expect(page.getByTestId('weekplan-grid')).toBeVisible({ timeout: 20_000 })

  // The pages schools depend on most, opened without changing anything. Each must load its
  // content, and no API call may fail while it does.
  const apiErrors: string[] = []
  page.on('response', (r) => {
    if (r.status() >= 400 && new URL(r.url()).pathname.startsWith('/api/')) {
      apiErrors.push(`HTTP ${r.status()} ${where(r.url())} on ${where(page.url())}`)
    }
  })
  // A page may also wait for an API call its test id doesn't depend on (the SFO week plan).
  const pages: [string, ReturnType<typeof page.getByTestId>, string?][] = [
    [`/klasser/${classId}/skema/${schemaId}`, page.getByTestId('schema-lesson').first()],
    ['/mig/skema', page.getByTestId('my-schedule-grid').or(page.getByTestId('my-schedule-empty'))],
    ['/sfo', page.getByTestId('sfo-page'), '/api/v1/sfo/week-plan'],
    [
      '/ferieindmelding',
      page.getByTestId('vacation-windows-empty').or(page.locator('[data-testid^="vacation-window-"]').first()),
    ],
    ['/abonnement', page.getByTestId('billing-status')],
  ]
  for (const [path, loaded, apiPath] of pages) {
    const response = apiPath
      ? page.waitForResponse((r) => new URL(r.url()).pathname === apiPath, { timeout: 20_000 })
      : undefined
    await page.goto(path)
    await expect(loaded, `${path} did not load`).toBeVisible({ timeout: 20_000 })
    if (response) expect((await response).ok(), `${apiPath} failed on ${path}`).toBe(true)
  }
  expect(apiErrors).toEqual([])

  await page.getByTestId('logout-button').click()
  await page.waitForURL((url) => url.pathname === '/', { timeout: 30_000 })
})
