import { test, expect } from '@playwright/test'
import { api } from './parents'

// The SFO week plan is admin-only: the plan page and its print view are the two places that read
// it. Week notes are one value per school and week, so parallel runs would overwrite each other.
// The test fills its own vagt instead, at a free random time so it gets a row of its own.

test('admin staffs an SFO vagt and describes the week, and the print view shows it', async ({ page }) => {
  test.setTimeout(90_000)
  // The print view opens the print dialog by itself.
  await page.addInitScript(() => {
    window.print = () => {}
  })
  await page.goto('/dashboard')

  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  const staffName = `Pædagog ${stamp}`
  const staffId = (
    await api<{ id: string }>(page, 'POST', '/staff', {
      name: staffName,
      email: `paedagog-${stamp}@testskole.dk`,
      role: 'Teacher',
    })
  ).id
  // The grid shows one vagt per day and time, so pick a random day and time no vagt uses yet.
  const taken = new Set(
    (await api<{ dayOfWeek: number; startTime: string }[]>(page, 'GET', '/sfo/shifts')).map(
      (s) => `${s.dayOfWeek} ${s.startTime.slice(0, 5)}`
    )
  )
  const free = Array.from({ length: 5 * 60 }, (_, i) => ({
    dayOfWeek: 1 + Math.floor(i / 60),
    minute: String(i % 60).padStart(2, '0'),
  })).filter((c) => !taken.has(`${c.dayOfWeek} 06:${c.minute}`))
  const { dayOfWeek, minute } = free[Math.floor(Math.random() * free.length)]
  const shift = await api<{ id: string }>(page, 'POST', '/sfo/shifts', {
    dayOfWeek,
    startTime: `06:${minute}`,
    endTime: `07:${minute}`,
    label: `Morgen ${stamp}`,
  })
  const activity = `Bål og snobrød ${stamp}`

  try {
    await page.goto('/sfo')
    const cell = page.getByTestId(`sfo-cell-${shift.id}`)
    await expect(cell).toBeVisible({ timeout: 15_000 })

    // Add the medarbejder. The dialog shows them at once and drops them from the picker.
    await cell.click()
    await page.getByTestId('sfo-staff-input').fill(staffName)
    await page.getByTestId(`sfo-staff-option-${staffId}`).click()
    await expect(page.getByTestId(`sfo-staff-chip-${staffId}`)).toBeVisible()
    await page.getByTestId('sfo-staff-input').fill(staffName)
    await expect(page.getByTestId(`sfo-staff-option-${staffId}`)).toHaveCount(0)

    // Describe this week's activity and save. The dialog closes.
    await page.getByTestId('sfo-description-input').fill(activity)
    await page.getByTestId('sfo-description-save').click()
    await expect(page.getByTestId('sfo-description-save')).toBeHidden()
    await expect(cell).toContainText(staffName)
    await expect(cell).toContainText(activity)
    await page.reload()
    await expect(cell).toContainText(activity, { timeout: 15_000 })
    await expect(cell).toContainText(staffName)

    // The print view for the same week shows both.
    const printUrl = await page.getByTestId('sfo-print-link').getAttribute('href')
    await page.goto(printUrl!)
    const printed = page.getByTestId(`sfo-print-cell-${shift.id}`)
    await expect(printed).toContainText(activity, { timeout: 15_000 })
    await expect(printed).toContainText(staffName)
  } finally {
    await api(page, 'DELETE', `/sfo/shifts/${shift.id}`)
  }
})
