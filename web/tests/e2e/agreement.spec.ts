import { test, expect } from '@playwright/test'

test.use({ storageState: { cookies: [], origins: [] } })

// The banner that asks an admin to accept a new version of the databehandleraftale and handelsbetingelser.
// The seeded admin is a superadmin, who never sees it, so the test signs up a school. That school has just
// accepted the current version, so the status is faked. The acceptance itself is a real request.
test('admin accepts the updated agreement with the school’s legal name and CVR', async ({ page }) => {
  await page.goto('/signup')
  await page.getByTestId('signup-name').fill('Aftale Testskole')
  await page.getByTestId('signup-first-name').fill('Anne')
  await page.getByTestId('signup-last-name').fill('Jensen')
  await page.getByTestId('signup-email').fill(`e2e-aftale-${Date.now()}@testskole.dk`)
  await page.getByTestId('signup-password').fill('TestPass123!')
  await page.getByTestId('legal-name').fill('Aftale Testskole S/I')
  await page.getByTestId('legal-cvr').fill('12345678')
  await page.getByTestId('signup-accept-dpa').check()
  await page.getByTestId('signup-submit').click()
  await expect(page).toHaveURL(/\/setup/, { timeout: 15_000 })

  await page.route('**/api/v1/data-processing-agreement', (route) =>
    route.fulfill({
      json: { currentVersion: '1.3', acceptedCurrentVersion: false, acceptedVersion: '1.2', legalName: null, cvr: null },
    })
  )
  await page.goto('/klasser')
  await expect(page.getByTestId('dpa-banner')).toBeVisible({ timeout: 30_000 })
  await page.getByTestId('dpa-open').click()

  const accept = page.getByTestId('dpa-accept')
  await expect(accept).toBeDisabled()
  await page.getByTestId('legal-name').fill('Aftale Testskole S/I')
  await page.getByTestId('legal-cvr').fill('1234')
  await expect(accept).toBeDisabled()
  await page.getByTestId('legal-cvr').fill('12 34 56 78')

  const response = page.waitForResponse('**/api/v1/data-processing-agreement/acceptance')
  await accept.click()
  expect((await response).status()).toBe(204)
  await expect(accept).toBeHidden()
})
