import { expect, test } from '@playwright/test'
import { fillSchool, invitationToken } from './parents'

// The seeded admin is the superadmin (storageState). The partner and the school use their own browsers.
test('a school signs up through a partner link, gets the longer trial and shows on Mine skoler', async ({
  page,
  browser,
}) => {
  test.setTimeout(120_000)
  const id = Date.now().toString()
  const partnerEmail = `partner-${id}@eksempel.dk`
  const code = `E2E-${id}`
  const schoolName = `Partnerskolen ${id}`

  // Superadmin creates and invites the partner.
  await page.goto('/backoffice/partnere')
  await page.getByTestId('partner-new').click()
  await page.getByTestId('partner-name').fill(`Testpartner ${id}`)
  await page.getByTestId('partner-email').fill(partnerEmail)
  await page.getByTestId('partner-percent').fill('10')
  await page.getByTestId('partner-code').fill(code)
  await page.getByTestId('partner-create').click()
  const card = page.getByTestId('partner-card').filter({ hasText: partnerEmail })
  await card.getByTestId('partner-invite').click()
  await expect(card).toContainText('mangler adgangskode', { timeout: 15_000 })

  const token = await invitationToken(page, partnerEmail, Number(id) - 5_000, 'partner-invitation')

  // The partner chooses a password and lands on Mine skoler on their phone.
  const partnerContext = await browser.newContext({
    storageState: { cookies: [], origins: [] },
    viewport: { width: 360, height: 780 },
  })
  const partnerPage = await partnerContext.newPage()
  await partnerPage.goto(`/partner-invitation/${token}`)
  await partnerPage.getByTestId('partner-password').fill('TestPass123!')
  await partnerPage.getByTestId('partner-password-submit').click()
  await expect(partnerPage).toHaveURL(/\/partner$/, { timeout: 15_000 })

  // They pick a trial length for this school, and the QR page shows nothing about their commission.
  await partnerPage.getByTestId('partner-trial-60').click({ timeout: 15_000 })
  await expect(partnerPage.getByTestId('partner-qr')).toBeVisible()
  await expect(partnerPage.getByTestId('partner-commission-total')).toHaveCount(0)
  await expect(partnerPage.getByTestId('partner-schools-link')).toHaveCount(0)
  const link = (await partnerPage.getByTestId('partner-link').textContent())!.trim()
  expect(link).toContain(`/signup?ref=${code}&dage=60`)

  // The school opens the link.
  const schoolContext = await browser.newContext({ storageState: { cookies: [], origins: [] } })
  const schoolPage = await schoolContext.newPage()
  await schoolPage.goto(link)
  await expect(schoolPage.getByTestId('signup-trial')).toContainText('60 dages gratis')
  await fillSchool(schoolPage, schoolName)
  await schoolPage.getByTestId('signup-first-name').fill('Anne')
  await schoolPage.getByTestId('signup-last-name').fill('Jensen')
  await schoolPage.getByTestId('signup-email').fill(`partnerskole-${id}@testskole.dk`)
  await schoolPage.getByTestId('signup-password').fill('TestPass123!')
  await schoolPage.getByTestId('signup-accept-dpa').check()
  await schoolPage.getByTestId('signup-submit').click()
  await expect(schoolPage).toHaveURL(/\/setup/, { timeout: 15_000 })

  await partnerPage.goto('/partner/skoler')
  await expect(partnerPage.getByTestId('partner-schools')).toContainText(schoolName, { timeout: 15_000 })
  await expect(partnerPage.getByTestId('partner-schools')).toContainText('Prøveperiode til')

  // A partner has no school pages.
  await partnerPage.goto('/dashboard')
  await expect(partnerPage).toHaveURL(/\/partner$/, { timeout: 15_000 })

  // But they can manage their own login.
  await partnerPage.goto('/min-konto')
  await expect(partnerPage.getByTestId('account-status-off')).toBeVisible({ timeout: 15_000 })

  await partnerContext.close()
  await schoolContext.close()
})

test('an unknown code shows the normal trial', async ({ browser }) => {
  const context = await browser.newContext({ storageState: { cookies: [], origins: [] } })
  const page = await context.newPage()
  await page.goto('/signup?ref=FINDES-IKKE')
  await expect(page.getByTestId('signup-trial')).toContainText('30 dages gratis')
  await context.close()
})
