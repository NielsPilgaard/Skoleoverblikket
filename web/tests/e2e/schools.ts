import { expect, type Page } from '@playwright/test'
import { fillSchool } from './parents'

/**
 * Signs up a fresh school and lands on the setup wizard, logged in as its admin. The spec must not carry the
 * global auth state, or Keycloak skips the flow.
 */
export async function signUpSchool(page: Page, name: string, emailPrefix: string) {
  await page.goto('/signup')
  await fillSchool(page, name)
  await page.getByTestId('signup-first-name').fill('Anne')
  await page.getByTestId('signup-last-name').fill('Jensen')
  await page.getByTestId('signup-email').fill(`${emailPrefix}-${Date.now()}@testskole.dk`)
  await page.getByTestId('signup-password').fill('TestPass123!')
  await page.getByTestId('signup-accept-dpa').check()
  await page.getByTestId('signup-submit').click()
  await expect(page).toHaveURL(/\/setup/, { timeout: 20_000 })
}
