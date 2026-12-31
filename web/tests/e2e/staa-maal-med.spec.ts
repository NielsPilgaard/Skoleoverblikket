import { test, expect } from '@playwright/test'
import { api, invitationToken } from './parents'
import { createClassWithSchema, createTeacher } from './schemas'

// Stå mål med measures each klasse's active schema against UVM's vejledende timetal. The admin
// reads it before a tilsyn, the bestyrelse on its own pages. Both must show the same hours as the
// API. The arithmetic itself is covered by the API integration tests.

type Coverage = {
  classes: { classId: string; subjects: { category: string; annualHours: number; vejledendeAnnualHours: number }[] }[]
}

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
