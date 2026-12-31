import { test, expect } from '@playwright/test'
import { api } from './parents'
import { createClassWithSchema } from './schemas'

// Staff schedule views must work on a phone. Runs in the mobile project (phone size, touch).

test('a lærer sees their lektion on a phone without sideways scrolling', async ({ page }) => {
  await page.goto('/dashboard')

  // /mig/skema shows the logged-in user's schedule, so the lærer is the seeded admin's staff row.
  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const course = `Mobil ${stamp}`
  const courseId = (await api<{ id: string }>(page, 'POST', '/courses', { name: course })).id
  const me = await api<{ id: string }>(page, 'GET', '/staff/me')
  const klass = await createClassWithSchema(page, `E2E mobil ${stamp}`)
  await api(page, 'PUT', `/classes/${klass.classId}/schemas/${klass.schemaId}/slots`, {
    timeSlotId: klass.timeSlotId,
    weekday: 'Wednesday',
    courseId,
    staffIds: [me.id],
  })

  await page.goto('/mig/skema')
  const grid = page.getByTestId('my-schedule-grid')
  await expect(grid).toContainText(course, { timeout: 15_000 })
  // The page doesn't scroll sideways. The week table scrolls inside its own box, as on every
  // schedule view, so that box isn't checked.
  const main = page.getByTestId('app-main')
  expect(await main.evaluate((el) => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(0)
  expect(await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)).toBeLessThanOrEqual(0)
})
