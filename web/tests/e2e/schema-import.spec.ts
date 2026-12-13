import { test, expect } from '@playwright/test'
import { api } from './parents'
import { createClassWithSchema, createTeacher, START } from './schemas'

// The language model isn't called here: its answer is stubbed at the import endpoint. Reading files,
// redaction and matching are covered by SchemaImportTests in the API.

test('admin imports an old schedule, picks an unknown lærer and adds the lektioner', async ({ page }) => {
  test.setTimeout(120_000)
  await page.goto('/dashboard')

  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const course = `Historie ${stamp}`
  const courseId = (await api<{ id: string }>(page, 'POST', '/courses', { name: course })).id
  const teacher = `Lærer ${stamp}`
  const teacherId = await createTeacher(page, teacher)
  const { schemaId, timeSlotId, url } = await createClassWithSchema(page, `E2E import ${stamp}`)

  // The import is hidden without an API key for the model, which CI doesn't have.
  await page.route(`**/schemas/${schemaId}`, async (route) => {
    const response = await route.fetch()
    await route.fulfill({ response, json: { ...(await response.json()), canImport: true } })
  })
  const lesson = { courseId, courseName: course, fileTime: START, timeSlotId, roomId: null, roomName: null }
  let freeBudgetUsed = true
  await page.route(`**/schemas/${schemaId}/import`, (route) => {
    if (freeBudgetUsed) {
      return route.fulfill({
        status: 402,
        contentType: 'application/problem+json',
        json: { status: 402, detail: 'Skolen har brugt den AI, der er gratis hver måned.' },
      })
    }
    return route.fulfill({
      json: {
        slots: [
          { ...lesson, weekday: 'Monday', teacherId, teacherName: teacher },
          { ...lesson, weekday: 'Tuesday', teacherId: null, teacherName: 'XY' },
          { ...lesson, weekday: 'Wednesday', teacherId, teacherName: teacher },
          { ...lesson, weekday: 'Thursday', teacherId, teacherName: teacher, timeSlotId: null, fileTime: '15:00' },
        ],
      },
    })
  })

  await page.goto(url)
  await page.getByTestId('schema-import').click()
  await page.getByTestId('schema-import-file').setInputFiles({
    name: 'skema.csv',
    mimeType: 'text/csv',
    buffer: Buffer.from('Mandag;Historie'),
  })
  await page.getByTestId('schema-import-submit').click()

  // Without a subscription, a used budget says where to get more. Trying again after upgrading works.
  const upgrade = page.getByTestId('schema-import-upgrade')
  await expect(upgrade).toContainText('gratis hver måned')
  await expect(upgrade.getByRole('link')).toHaveAttribute('href', '/abonnement')
  freeBudgetUsed = false
  await page.getByTestId('schema-import-submit').click()

  // Nothing is saved yet. A lektion without a place in the lesson structure is listed, not lost.
  const suggestions = page.getByTestId('schema-suggestion')
  await expect(suggestions).toHaveCount(3)
  await expect(page.getByTestId('schema-lesson')).toHaveCount(0)
  await expect(page.getByTestId('schema-import-unplaced')).toContainText('Torsdag 15:00')

  // Remove one, then add all: the one with an unknown lærer stays until the admin picks who it is.
  const cell = (weekday: string) => page.getByTestId(`schema-cell-${START}-${weekday}`)
  await cell('Wednesday').getByTestId('schema-suggestion-reject').click()
  await page.getByTestId('schema-suggestions-accept-all').click()
  await expect(cell('Monday').getByTestId('schema-lesson')).toContainText(teacher)
  await expect(suggestions).toHaveCount(1)
  await expect(cell('Tuesday').getByTestId('schema-suggestion-accept')).toBeDisabled()
  await page.getByTestId('schema-import-pick-teacher').selectOption(teacherId)
  await cell('Tuesday').getByTestId('schema-suggestion-accept').click()
  await expect(cell('Tuesday').getByTestId('schema-lesson')).toContainText(teacher)

  await page.reload()
  await expect(page.getByTestId('schema-lesson')).toHaveCount(2, { timeout: 15_000 })
  await expect(cell('Wednesday').getByTestId('schema-lesson')).toHaveCount(0)
})
