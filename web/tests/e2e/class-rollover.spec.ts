import { test, expect } from '@playwright/test'
import { api } from './parents'

// Årsrul runs once a year and touches every klasse. The page suggests a new name for every klasse
// in the school, so the test puts every row it didn't create back to its current name, and checks
// the confirm dialog counts exactly its own changes before confirming. Debugskolen's seeded klasser
// and other tests' klasser are never renamed.

test('admin rolls the year: renames, archives and creates klasser', async ({ page }) => {
  test.setTimeout(120_000)
  await page.goto('/dashboard')

  const stamp = `${Date.now()}-${Math.floor(Math.random() * 1000)}`
  // The suggestion bumps the last number in the name, so the stamp goes before the klassetrin.
  const moving = `E2E ${stamp} 4.a`
  const moved = `E2E ${stamp} 5.a`
  const leaving = `E2E ${stamp} 9.a`
  const arriving = `E2E ${stamp} 0.a`
  const movingId = (await api<{ id: string }>(page, 'POST', '/classes', { name: moving, gradeLevel: 4 })).id
  const leavingId = (await api<{ id: string }>(page, 'POST', '/classes', { name: leaving, gradeLevel: 9 })).id
  let arrivingId: string | undefined

  try {
    await page.goto('/aarsrul')
    await page.getByTestId('year-roll-start').click({ timeout: 15_000 })

    // The test's 4.a gets the suggested 5.a. Every other row keeps its name.
    await expect(page.getByTestId(`rename-input-${moving}`)).toHaveValue(moved)
    const testIds = await page
      .locator('[data-testid^="rename-input-"]')
      .evaluateAll((inputs) => inputs.map((input) => input.getAttribute('data-testid')!))
    for (const testId of testIds) {
      const name = testId.slice('rename-input-'.length)
      if (name !== moving && name !== leaving) await page.getByTestId(testId).fill(name)
    }
    await page.getByTestId(`archive-checkbox-${leaving}`).check()
    await page.getByTestId('year-roll-add-class').click()
    await page.getByTestId('year-roll-new-class-input').fill(arriving)

    await page.getByTestId('year-roll-submit').click()
    await expect(page.getByTestId('year-roll-summary')).toContainText(
      'omdøber 1 klasse, arkiverer 1 klasse og opretter 1 ny klasse'
    )
    await page.getByTestId('year-roll-confirm').click()
    await expect(page.getByTestId('year-roll-success')).toBeVisible()

    // The archived klasse is listed under Arkiverede klasser.
    await page.getByTestId('year-roll-archived-tab').click()
    await expect(page.getByTestId(`archived-class-${leavingId}`)).toContainText(leaving)

    // Klasser: the renamed klasse keeps its row under the new name, the archived one is gone and
    // the new one is there.
    const classes = await api<{ id: string; name: string }[]>(page, 'GET', '/classes')
    arrivingId = classes.find((c) => c.name === arriving)?.id
    expect(arrivingId, `${arriving} was not created`).toBeDefined()
    await page.goto('/klasser')
    await expect(page.getByTestId(`class-row-${movingId}`)).toContainText(moved, { timeout: 15_000 })
    await expect(page.getByTestId(`class-row-${arrivingId}`)).toContainText(arriving)
    await expect(page.getByTestId(`class-row-${leavingId}`)).toHaveCount(0)
  } finally {
    await api(page, 'DELETE', `/classes/${movingId}`)
    if (arrivingId) await api(page, 'DELETE', `/classes/${arrivingId}`)
  }
})
