import { type APIRequestContext, expect, test } from '@playwright/test'

// Free migration help (tasks 56 and 101): the landing page offers it, /book-demo?emne=flytning asks for the
// current system, and Importer data links there.
const SITE_URL = process.env.SITE_URL ?? 'http://localhost:4321'

// The CI e2e stack runs the app only. Locally Aspire serves the site on 4321.
async function skipWithoutSite(request: APIRequestContext) {
  const siteUp = await request
    .get(SITE_URL, { timeout: 5_000 })
    .then((res) => res.ok())
    .catch(() => false)
  test.skip(!siteUp, `The public site is not running on ${SITE_URL}`)
}

test('Importer data links to the migration help form', async ({ page }) => {
  await page.goto('/import')
  await expect(page.getByTestId('import-migration-help-link')).toHaveAttribute(
    'href',
    /\/book-demo\?emne=flytning$/,
  )
  await expect(page.getByTestId('migration-guide-link')).toHaveAttribute('href', /\/skift-system$/)
})

test('landing page → /skift-system → flyttehjælp form', async ({ page, request }) => {
  await skipWithoutSite(request)

  await page.goto(SITE_URL)
  await page.getByTestId('hero-switch-link').click()
  await expect(page.getByTestId('switch-heading')).toBeVisible()
  await expect(page.getByTestId('switch-system').filter({ hasText: 'Skoleintra' })).toBeVisible()

  await page.getByTestId('switch-cta').click()
  await expect(page.getByTestId('migration-heading')).toBeVisible()
  await expect(page.getByTestId('migration-guide-link')).toHaveAttribute('href', '/skift-system')
})

test('landing page → flyttehjælp form → request is sent as Migration', async ({ page, request }) => {
  await skipWithoutSite(request)

  // Answer the POST here: the API side is covered by DemoRequestTests, and the endpoint allows 5 per 15 minutes.
  let body: Record<string, unknown> | undefined
  await page.route('**/api/v1/demo-request', async (route) => {
    body = route.request().postDataJSON()
    await route.fulfill({ status: 200 })
  })

  await page.goto(SITE_URL)
  await page.getByTestId('migration-section').getByTestId('migration-cta').click()
  await expect(page.getByTestId('migration-heading')).toBeVisible()

  await page.getByTestId('demo-name').fill('Hanne Nielsen')
  await page.getByTestId('demo-school').fill('Lærkely Friskole')
  await page.getByTestId('demo-email').fill('hanne@example.test')
  await page.getByTestId('demo-current-system').fill('Skoleintra')
  await page.getByTestId('demo-submit').click()

  await expect(page.getByTestId('migration-done')).toBeVisible()
  expect(body).toMatchObject({
    topic: 'Migration',
    navn: 'Hanne Nielsen',
    skole: 'Lærkely Friskole',
    email: 'hanne@example.test',
    currentSystem: 'Skoleintra',
  })
})

test('landing page demo form → request is sent as Demo', async ({ page, request }) => {
  await skipWithoutSite(request)

  let body: Record<string, unknown> | undefined
  await page.route('**/api/v1/demo-request', async (route) => {
    body = route.request().postDataJSON()
    await route.fulfill({ status: 200 })
  })

  await page.goto(SITE_URL)
  await page.getByTestId('hero-demo').click()
  await page.getByTestId('demo-name').fill('Hanne Nielsen')
  await page.getByTestId('demo-school').fill('Lærkely Friskole')
  await page.getByTestId('demo-email').fill('hanne@example.test')
  await page.getByTestId('demo-submit').click()

  await expect(page.getByTestId('demo-done')).toBeVisible()
  expect(body).toMatchObject({
    topic: 'Demo',
    navn: 'Hanne Nielsen',
    skole: 'Lærkely Friskole',
    email: 'hanne@example.test',
    besked: null,
    currentSystem: null,
  })
})

test('/book-demo without emne stays a demo request', async ({ page, request }) => {
  await skipWithoutSite(request)

  await page.goto(`${SITE_URL}/book-demo`)
  await expect(page.getByTestId('migration-heading')).toBeHidden()
  await expect(page.getByTestId('demo-current-system')).toBeHidden()
})
