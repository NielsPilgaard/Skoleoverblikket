import { test, expect } from '@playwright/test'
import { getPlanningDate } from '../../src/utils/isoWeek'
import { api } from './parents'
import { addDailyLesson, createClassWithSchema, createTeacher } from './schemas'
import { signUpSchool } from './schools'

// Vikardækning: the office reports a teacher absent on their behalf, opens the absence and covers
// a lektion with a suggested vikar. A new school has no holidays, so any weekday has lektioner.

test.use({ storageState: { cookies: [], origins: [] } })

test('office reports a teacher absent and assigns a vikar to a lektion', async ({ page }) => {
  test.setTimeout(120_000)
  await signUpSchool(page, 'E2E Vikar Skole', 'e2e-vikar')

  const courseId = (await api<{ id: string }>(page, 'POST', '/courses', { name: 'Vikarfag' })).id
  const stamp = Date.now()
  const teacher = `Thomas ${stamp}`
  const teacherId = await createTeacher(page, teacher)
  const vikar = `Vibeke ${stamp}`
  const vikarId = await createTeacher(page, vikar)
  await addDailyLesson(page, await createClassWithSchema(page, '4.a'), courseId, teacherId)

  // The form suggests the browser's today. On a weekend that has no lektioner, so make it Monday.
  const time = getPlanningDate()
  time.setHours(10)
  await page.clock.install({ time })
  await page.goto('/vikardaekning')
  await page.getByTestId('cover-report-for-staff').click({ timeout: 15_000 })
  await page.getByTestId('cover-report-staff').selectOption(teacherId)
  await page.getByTestId('cover-report-submit').click()

  const absence = page.locator('[data-testid^="cover-absence-"]').filter({ hasText: teacher })
  await absence.click({ timeout: 15_000 })
  await expect(page.getByRole('heading', { name: teacher })).toBeVisible({ timeout: 15_000 })

  const picker = page.locator('[data-testid^="cover-candidates-"]')
  await expect(picker).toHaveCount(1)
  const lessonTestId = (await picker.getAttribute('data-testid'))!.replace('cover-candidates-', 'cover-lesson-')
  await picker.selectOption(vikarId)

  await expect(page.getByTestId(lessonTestId)).toContainText(vikar, { timeout: 15_000 })
  await expect(page.getByTestId(lessonTestId.replace('cover-lesson-', 'cover-unassign-'))).toBeVisible()
})
