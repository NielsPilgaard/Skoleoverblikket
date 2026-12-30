import { test, expect } from '@playwright/test'
import { api, createParentLogin } from './parents'
import { createClassWithSchema, START, END } from './schemas'

// Billing: a school must be able to see its trial and start paying, and the module gate must let
// parents in while the Forældremodul is on. A broken gate locks every parent out at once.
// Debugskolen is seeded in its 30-day trial, during which every module is on.

// The API creates a real Checkout session: against stripe-mock in CI (docker-compose.staging.yml),
// against Stripe's test mode locally. Only the page Stripe would show is stubbed.
test('Abonner sends the admin to Stripe Checkout', async ({ page }) => {
  await page.route('https://checkout.stripe.com/**', (route) =>
    route.fulfill({ contentType: 'text/html', body: '<html><body>Stripe Checkout</body></html>' })
  )
  await page.goto('/abonnement')
  await page.getByTestId('billing-checkout').click({ timeout: 15_000 })
  await page.waitForURL(/^https:\/\/checkout\.stripe\.com\//, { timeout: 30_000 })
})

test('abonnement shows the trial with every module on, and a parent can use the parent pages', async ({
  page,
  browser,
  baseURL,
}) => {
  test.setTimeout(90_000)
  await page.goto('/abonnement')
  await expect(page.getByTestId('trial-status-card')).toContainText('Gratis prøveperiode', { timeout: 15_000 })
  await expect(page.getByTestId('billing-checkout')).toBeEnabled()
  await expect(page.getByTestId('module-card-ParentModule').getByTestId('module-active')).toBeVisible()
  await expect(page.getByTestId('module-card-BoardModule').getByTestId('module-active')).toBeVisible()

  // The parent's schedule comes from endpoints behind the Forældremodul.
  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const course = `Modul ${stamp}`
  const courseId = (await api<{ id: string }>(page, 'POST', '/courses', { name: course })).id
  const teacherId = (await api<{ id: string }>(page, 'GET', '/staff/me')).id
  const klass = await createClassWithSchema(page, `E2E modul ${stamp}`)
  await api(page, 'PUT', `/classes/${klass.classId}/schemas/${klass.schemaId}/slots`, {
    timeSlotId: klass.timeSlotId,
    weekday: 'Thursday',
    courseId,
    staffIds: [teacherId],
  })
  const parent = await createParentLogin(page, browser, baseURL!, { classId: klass.classId })
  try {
    await expect(parent.page.getByTestId('parent-schema-page')).toBeVisible({ timeout: 15_000 })
    await expect(parent.page.getByTestId(`parent-schedule-cell-${START}-${END}-Thursday`)).toContainText(course, {
      timeout: 15_000,
    })
  } finally {
    await parent.dispose()
  }
})
