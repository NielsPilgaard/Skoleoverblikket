import { test, expect } from '@playwright/test'

test.use({ storageState: { cookies: [], origins: [] } })

function uniqueEmail() {
  return `e2e-${Date.now()}@testskole.dk`
}

test('signup creates a school and redirects to setup wizard', async ({ page }) => {
  const email = uniqueEmail()

  await page.goto('/signup')

  await page.getByTestId('signup-name').fill('E2E Testskole')
  await page.getByTestId('signup-first-name').fill('Anne')
  await page.getByTestId('signup-last-name').fill('Jensen')
  await page.getByTestId('signup-email').fill(email)
  await page.getByTestId('signup-password').fill('TestPass123!')
  await page.getByTestId('legal-name').fill('E2E Testskole S/I')
  await page.getByTestId('legal-cvr').fill('12345678')
  await page.getByTestId('signup-accept-dpa').check()

  await page.getByTestId('signup-submit').click()

  // Should land on the setup wizard — wait up to 15 s for the redirect + Keycloak init
  await expect(page).toHaveURL(/\/setup/, { timeout: 15_000 })

  // The wizard should be visible — first step heading
  await expect(page.getByRole('heading', { name: /skoledag/i })).toBeVisible({ timeout: 10_000 })
})

test('signup shows error when submitting duplicate email', async ({ page }) => {
  // Use the seeded debug admin account from the realm config
  const existingEmail = 'admin@debugskolen.dk'

  await page.goto('/signup')

  await page.getByTestId('signup-name').fill('Duplikat Skole')
  await page.getByTestId('signup-first-name').fill('Debug')
  await page.getByTestId('signup-last-name').fill('Admin')
  await page.getByTestId('signup-email').fill(existingEmail)
  await page.getByTestId('signup-password').fill('TestPass123!')
  await page.getByTestId('legal-name').fill('E2E Testskole S/I')
  await page.getByTestId('legal-cvr').fill('12345678')
  await page.getByTestId('signup-accept-dpa').check()

  await page.getByTestId('signup-submit').click()

  // Should stay on /signup and say the email is taken — never reuse the existing account
  await expect(page).toHaveURL('/signup', { timeout: 10_000 })
  await expect(page.getByTestId('signup-email-error')).toContainText('allerede en bruger', {
    timeout: 5_000,
  })
})

test('signup requires accepting the databehandleraftale', async ({ page }) => {
  await page.goto('/signup')

  await page.getByTestId('signup-name').fill('DPA Testskole')
  await page.getByTestId('signup-first-name').fill('Anne')
  await page.getByTestId('signup-last-name').fill('Jensen')
  await page.getByTestId('signup-email').fill(uniqueEmail())
  await page.getByTestId('signup-password').fill('TestPass123!')
  await page.getByTestId('legal-name').fill('E2E Testskole S/I')
  await page.getByTestId('legal-cvr').fill('12345678')

  const submit = page.getByTestId('signup-submit')
  await expect(submit).toBeDisabled()

  await page.getByTestId('signup-accept-dpa').check()
  await expect(submit).toBeEnabled()
})

test('signup links to the databehandleraftale on the marketing site', async ({ page }) => {
  await page.goto('/signup')
  await expect(page.getByTestId('signup-dpa-link')).toHaveAttribute(
    'href',
    'https://skoleoverblikket.dk/databehandleraftale'
  )
})

// Exception to the data-testid rule: browser agents and screen readers find fields by their label,
// so this test fails if a label stops naming its field.
test('signup fields are named by their labels', async ({ page }) => {
  await page.goto('/signup')
  await expect(page.getByLabel('Skolens navn *')).toHaveAttribute('autocomplete', 'organization')
  await expect(page.getByLabel('Fornavn *')).toHaveAttribute('autocomplete', 'given-name')
  await expect(page.getByLabel('Efternavn *')).toHaveAttribute('autocomplete', 'family-name')
  await expect(page.getByLabel('E-mail *')).toHaveAttribute('autocomplete', 'email')
  await expect(page.getByLabel('Adgangskode *', { exact: true })).toHaveAttribute(
    'autocomplete',
    'new-password',
  )
})
