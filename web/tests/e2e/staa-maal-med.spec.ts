import { test, expect } from '@playwright/test'
import { api, invitationToken } from './parents'
import { createClassWithSchema, createTeacher } from './schemas'

// Stå mål med measures each klasse's active schema against UVM's vejledende timetal. The admin
// reads it before a tilsyn, the bestyrelse on its own pages. Both must show the same hours as the
// API. The arithmetic itself is covered by the API integration tests.

type Coverage = {
  classes: { classId: string; subjects: { category: string; annualHours: number; vejledendeAnnualHours: number }[] }[]
}

test('a projekt fag counts towards each fag it is split over', async ({ page }) => {
  await page.goto('/fag')
  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const name = `Projekt ${stamp}`

  await page.getByTestId('course-create').click()
  await page.getByTestId('course-name').fill(name)
  await page.getByTestId('course-category').selectOption('Dansk')
  await page.getByTestId('course-split-toggle').click()
  await page.getByTestId('category-percent-0').fill('60')
  await page.getByTestId('category-share-1').selectOption('Historie')
  // 60 + 50 is too much, so it can't be saved yet.
  await expect(page.getByTestId('category-shares-status')).toContainText('110 %')
  await expect(page.getByTestId('course-save')).toBeDisabled()
  await page.getByTestId('category-percent-1').fill('40')
  await page.getByTestId('course-save').click()
  await expect(page.getByTestId('course-list')).toContainText(name)

  const courses = await api<{ id: string; name: string }[]>(page, 'GET', '/courses')
  const courseId = courses.find((c) => c.name === name)!.id
  const klass = await createClassWithSchema(page, `E2E projekt ${stamp}`)
  await api(page, 'PUT', `/classes/${klass.classId}/schemas/${klass.schemaId}/slots`, {
    timeSlotId: klass.timeSlotId,
    weekday: 'Monday',
    courseId,
    staffIds: [await createTeacher(page, `Lærer projekt ${stamp}`)],
  })

  await page.goto('/staa-maal-med')
  const row = page.getByTestId(`coverage-row-${klass.classId}`)
  for (const category of ['Dansk', 'Historie']) {
    await expect(row.getByTestId(`coverage-subject-${category}`)).toHaveAttribute('title', /· [1-9]\d*t \//, { timeout: 15_000 })
  }
})

test('a scheduled fag shows with its hours for the admin and the bestyrelse', async ({ page, browser, baseURL }) => {
  test.setTimeout(120_000)
  await page.goto('/dashboard')

  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const klass = await createClassWithSchema(page, `E2E dækning ${stamp}`)
  const courseId = (
    await api<{ id: string }>(page, 'POST', '/courses', { name: `Dansk ${stamp}`, category: 'Dansk' })
  ).id
  const teacherId = await createTeacher(page, `Lærer dækning ${stamp}`)
  for (const weekday of ['Monday', 'Tuesday']) {
    await api(page, 'PUT', `/classes/${klass.classId}/schemas/${klass.schemaId}/slots`, {
      timeSlotId: klass.timeSlotId,
      weekday,
      courseId,
      staffIds: [teacherId],
    })
  }

  const email = `bestyrelse-daekning-${stamp}@example.dk`
  const invitedAt = Date.now() - 1_000
  const member = await api<{ id: string }>(page, 'POST', '/board-members/invite', {
    name: `Bestyrelse ${stamp}`,
    email,
  })
  const boardContext = await browser.newContext({ baseURL, storageState: { cookies: [], origins: [] } })

  try {
    const coverage = await api<Coverage>(page, 'GET', '/compliance-coverage/coverage')
    const dansk = coverage.classes
      .find((c) => c.classId === klass.classId)!
      .subjects.find((s) => s.category === 'Dansk')!
    expect(dansk.annualHours).toBeGreaterThan(0)
    const hours = `${dansk.annualHours}t / ${dansk.vejledendeAnnualHours}t`

    // Admin: the klasse's Dansk shows as scheduled, with the hours from the API.
    await page.goto('/staa-maal-med')
    const adminDansk = page.getByTestId(`coverage-row-${klass.classId}`).getByTestId('coverage-subject-Dansk')
    await expect(adminDansk).toHaveAttribute('title', new RegExp(`· ${hours}$`), { timeout: 15_000 })

    // Bestyrelse: a new member accepts the invitation and sees the same.
    const token = await invitationToken(page, email, invitedAt, 'board-invitation')
    const board = await boardContext.newPage()
    await board.goto(`/board-invitation/${token}`)
    await board.getByTestId('board-invitation-password').fill('Bestyrelse123!', { timeout: 15_000 })
    await board.getByTestId('board-invitation-accept').click()
    await board.waitForURL(/\/bestyrelse\/oversigt/, { timeout: 15_000 })
    await board.goto('/bestyrelse/staa-maal-med')
    const boardDansk = board.getByTestId(`coverage-row-${klass.classId}`).getByTestId('coverage-subject-Dansk')
    await expect(boardDansk).toHaveAttribute('title', new RegExp(`· ${hours}$`), { timeout: 15_000 })
  } finally {
    await boardContext.close()
    await api(page, 'DELETE', `/board-members/${member.id}`)
  }
})
