import { test, expect } from '@playwright/test'
import { fillSchool } from './parents'

test.use({ storageState: { cookies: [], origins: [] } })

function uniqueEmail() {
  return `e2e-${Date.now()}@testskole.dk`
}

test('signup creates a school and redirects to setup wizard', async ({ page }) => {
  const email = uniqueEmail()

  await page.goto('/signup')

  await fillSchool(page, 'E2E Testskole')
  await page.getByTestId('signup-first-name').fill('Anne')
  await page.getByTestId('signup-last-name').fill('Jensen')
  await page.getByTestId('signup-email').fill(email)
  await page.getByTestId('signup-password').fill('TestPass123!')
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

  await fillSchool(page, 'Duplikat Skole')
  await page.getByTestId('signup-first-name').fill('Debug')
  await page.getByTestId('signup-last-name').fill('Admin')
  await page.getByTestId('signup-email').fill(existingEmail)
  await page.getByTestId('signup-password').fill('TestPass123!')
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

  await fillSchool(page, 'DPA Testskole')
  await page.getByTestId('signup-first-name').fill('Anne')
  await page.getByTestId('signup-last-name').fill('Jensen')
  await page.getByTestId('signup-email').fill(uniqueEmail())
  await page.getByTestId('signup-password').fill('TestPass123!')

  const submit = page.getByTestId('signup-submit')
  await expect(submit).toBeDisabled()

  await page.getByTestId('signup-accept-dpa').check()
  await expect(submit).toBeEnabled()
})

// The CVR register is faked: it is an outside service.
test('signup finds the school by name or CVR number in one field', async ({ page }) => {
  const school = { name: 'OPSLAG FRISKOLE S/I', cvr: '87654321', address: 'Skolevej 1, 5856 Ryslinge' }
  const other = { name: 'Opslag Efterskole', cvr: '11223344', address: 'Andenvej 2, 5000 Odense C' }
  await page.route('**/api/v1/company-lookup?**', (route) => {
    const query = new URL(route.request().url()).searchParams.get('query')
    return route.fulfill({ json: query === '87 65 43 21' ? [school] : [other, school] })
  })
  await page.goto('/signup')

  // By name: pick the right one from the list. The school's name follows.
  await page.getByTestId('company-search').fill('opslag')
  await expect(page.getByTestId('company-match')).toHaveCount(2)
  await page.getByTestId('company-match').filter({ hasText: 'Skolevej 1' }).click()
  await expect(page.getByTestId('company-chosen')).toContainText('87654321')
  await expect(page.getByTestId('signup-name')).toHaveValue('Opslag Friskole')

  // By number: Enter picks the only match and doesn't submit the form.
  await page.getByTestId('company-change').click()
  await page.getByTestId('company-search').fill('87 65 43 21')
  await expect(page.getByTestId('company-match')).toHaveCount(1)
  await page.getByTestId('company-search').press('Enter')
  await expect(page.getByTestId('company-chosen')).toContainText('OPSLAG FRISKOLE S/I')
})

test('signup still works when the CVR register is down', async ({ page }) => {
  await page.route('**/api/v1/company-lookup?**', (route) => route.fulfill({ status: 503, json: {} }))
  await page.goto('/signup')
  await page.getByTestId('company-search').fill('Skrevet Selv')
  await expect(page.getByText('Vi kan ikke søge lige nu.')).toBeVisible()
  await page.getByTestId('company-manual').click()
  await expect(page.getByTestId('legal-name')).toHaveValue('Skrevet Selv')
  await page.getByTestId('legal-cvr').fill('12345678')
  await expect(page.getByTestId('signup-name')).toHaveValue('Skrevet Selv')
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
  await expect(page.getByLabel('Find jeres skole *')).toHaveAttribute('type', 'search')
  await expect(page.getByLabel('Fornavn *')).toHaveAttribute('autocomplete', 'given-name')
  await expect(page.getByLabel('Efternavn *')).toHaveAttribute('autocomplete', 'family-name')
  await expect(page.getByLabel('E-mail *')).toHaveAttribute('autocomplete', 'email')
  await expect(page.getByLabel('Adgangskode *', { exact: true })).toHaveAttribute(
    'autocomplete',
    'new-password',
  )
  await fillSchool(page, 'Navngivet Skole')
  await expect(page.getByLabel('Navn i CVR-registret *')).toHaveValue('Navngivet Skole S/I')
  await expect(page.getByLabel('CVR-nummer *')).toHaveValue('12345678')
  await expect(page.getByLabel('Skolens navn *')).toHaveAttribute('autocomplete', 'organization')
})
