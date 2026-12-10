import { test, expect } from '@playwright/test'
import { getISOWeek } from '../../src/utils/isoWeek'
import { api, createParentLogin } from './parents'

// Ferieindmelding is used once a season, so a break goes unnoticed until a whole school hits it.
// The window is created through the API (the create dialog's calendar can't be driven by test id);
// opening, registering, reading the answers and closing go through the UI.

// Danish time, also in CI: local midnight is the day before in UTC, which once shifted every
// registered week to the Sunday before.
test.use({ timezoneId: 'Europe/Copenhagen' })

/** yyyy-mm-dd of a local date. */
function iso(d: Date): string {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

test('admin opens a window, a parent registers a week, admin sees it and closes the window', async ({
  page,
  browser,
  baseURL,
}) => {
  test.setTimeout(120_000)
  await page.goto('/dashboard')

  // Two weeks of care next summer, starting on a Monday.
  const firstMonday = new Date(new Date().getFullYear() + 1, 6, 1)
  firstMonday.setDate(firstMonday.getDate() + ((8 - firstMonday.getDay()) % 7))
  const secondMonday = new Date(firstMonday)
  secondMonday.setDate(secondMonday.getDate() + 7)
  const careEnd = new Date(secondMonday)
  careEnd.setDate(careEnd.getDate() + 4)

  const title = `Sommerferie ${Date.now()}-${Math.floor(Math.random() * 1000)}`
  await api(page, 'POST', '/vacation-registration', {
    title,
    registrationDeadline: `${firstMonday.getFullYear()}-06-01`,
    careStartDate: iso(firstMonday),
    careEndDate: iso(careEnd),
    granularity: 'Weeks',
    isOpen: false,
  })
  // Create returns no body.
  const windows = await api<{ id: string; title: string }[]>(page, 'GET', '/vacation-registration')
  const window = windows.find((w) => w.title === title)!
  const parent = await createParentLogin(page, browser, baseURL!)
  try {
    // Admin opens the window from the list.
    await page.goto('/ferieindmelding')
    const row = page.getByTestId(`vacation-window-${window.id}`)
    await expect(row).toContainText('Lukket', { timeout: 15_000 })
    await row.getByTestId('vacation-window-toggle').click()
    await expect(row).toContainText('Åben')

    // The parent ticks the second week and saves. The week is stored as its Monday.
    await parent.page.goto('/foraeldrevisning/ferieindmelding')
    const child = parent.page.getByTestId(`vacation-open-window-${window.id}`).getByTestId(`vacation-child-${parent.studentId}`)
    await child.getByTestId(`vacation-week-${iso(secondMonday)}`).check({ timeout: 15_000 })
    await child.getByTestId('vacation-entry-save').click()
    await expect(child.getByTestId('vacation-entry-saved')).toBeVisible()
    await parent.page.reload()
    await expect(child.getByTestId(`vacation-week-${iso(secondMonday)}`)).toBeChecked({ timeout: 15_000 })
    await expect(child.getByTestId(`vacation-week-${iso(firstMonday)}`)).not.toBeChecked()

    // Admin sees the answer on the detail page, with the right week number.
    await row.getByTestId('vacation-window-answers').click()
    const entry = page.getByTestId('vacation-entry')
    await expect(entry).toHaveCount(1, { timeout: 15_000 })
    await expect(entry).toContainText(parent.studentName)
    await expect(entry).toContainText(parent.parentName)
    await expect(entry).toContainText(`Uge ${getISOWeek(secondMonday)}`)

    // Admin closes the window. A parent who still has the page open can't save any more, and after
    // a reload the window is gone.
    await page.goto('/ferieindmelding')
    await row.getByTestId('vacation-window-toggle').click()
    await expect(row).toContainText('Lukket')
    await child.getByTestId(`vacation-week-${iso(firstMonday)}`).check()
    await child.getByTestId('vacation-entry-save').click()
    await expect(child.getByTestId('vacation-entry-error')).toBeVisible()
    await parent.page.reload()
    await expect(parent.page.getByTestId(`vacation-open-window-${window.id}`)).toHaveCount(0)
  } finally {
    await parent.dispose()
  }
})
