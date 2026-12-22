import { test, expect } from '@playwright/test'
import { api } from './parents'

// Laptops search from "Hvad vil du?" at the top of the sidebar (task 90, phase 1): pages by their
// label or another word for them, then klasser, medarbejdere, lokaler and elever.

test('admin: finds pages by other words for them, by keyboard', async ({ page }) => {
  await page.goto('/dashboard')
  const box = page.getByTestId('sidebar-search')
  const results = page.getByTestId('sidebar-search-results')
  await expect(box).toBeVisible({ timeout: 15_000 })

  // "sygemelding" isn't in any label, but it is what Hanne types for Vikardækning.
  await box.fill('sygemelding')
  await expect(results.getByTestId('sidebar-search-page-vikardaekning')).toBeVisible()
  await box.press('Enter')
  await expect(page).toHaveURL(/\/vikardaekning$/)
  await expect(box).toHaveValue('')
  await expect(results).toBeHidden()

  // A label match comes before a keyword match: Ferietilmelding, then Kalender.
  await box.fill('ferie')
  const options = results.getByRole('option')
  await expect(options.first()).toHaveAttribute('data-testid', 'sidebar-search-page-ferieindmelding')
  await expect(options.nth(1)).toHaveAttribute('data-testid', 'sidebar-search-page-kalender')
  await box.press('ArrowDown')
  await expect(options.nth(1)).toHaveAttribute('aria-selected', 'true')
  await box.press('Enter')
  await expect(page).toHaveURL(/\/kalender$/)

  // School-wide ringetider live in Indstillinger.
  await box.fill('ringetider')
  await results.getByTestId('sidebar-search-page-indstillinger').click()
  await expect(page).toHaveURL(/\/indstillinger$/)

  await box.fill('xyzzy')
  await expect(page.getByTestId('sidebar-search-empty')).toHaveText('Intet matcher')
  await box.press('Escape')
  await expect(box).toHaveValue('')
  await expect(results).toBeHidden()
})

test('admin: finds a klasse and opens it', async ({ page }) => {
  await page.goto('/dashboard')
  await expect(page.getByTestId('sidebar-search')).toBeVisible({ timeout: 15_000 })
  const className = `Søgefelt ${Date.now()}`
  const klass = await api<{ id: string }>(page, 'POST', '/classes', { name: className, gradeLevel: 2 })
  try {
    await page.getByTestId('sidebar-search').fill(className)
    const hit = page.getByTestId('sidebar-search-record-class')
    await expect(hit).toContainText(className)
    await hit.click()
    // Klasser opens the class's panel, then drops ?classId= from the URL.
    await expect(page).toHaveURL(/\/klasser$/)
    await expect(page.getByTestId(`class-expand-${klass.id}`)).toHaveAttribute('aria-expanded', 'true')
  } finally {
    await api(page, 'DELETE', `/classes/${klass.id}`)
  }
})

test('admin: a question finds the help article, which leads to the page', async ({ page }) => {
  await page.goto('/dashboard')
  const box = page.getByTestId('sidebar-search')
  await expect(box).toBeVisible({ timeout: 15_000 })

  // A whole question matches no page; the article answers it.
  await box.fill('hvordan tilføjer jeg en ny lærer?')
  await page.getByTestId('sidebar-search-article-medarbejder-opret').click()
  await expect(page).toHaveURL(/\/hjaelp\/medarbejder-opret$/)
  await expect(page.getByTestId('help-article-title')).toHaveText('Tilføj en ny medarbejder')
  await expect(page.getByTestId('help-article-body')).toContainText('Opret medarbejder')

  await page.getByTestId('help-article-go').click()
  await expect(page).toHaveURL(/\/medarbejdere$/)

  // The end of the school year is a checklist, found without the word "årsrul".
  await box.fill('hvad gør vi, når skoleåret slutter?')
  await expect(page.getByRole('option').first()).toHaveAttribute(
    'data-testid',
    'sidebar-search-article-skoleaar-slut',
  )
  await box.press('Enter')
  await expect(page.getByTestId('help-article-body')).toContainText('Udfør årsrul')

  // Page names in the steps link to the page.
  await page.getByTestId('help-article-link').filter({ hasText: 'Kalender' }).click()
  await expect(page).toHaveURL(/\/kalender$/)
})

test('parent: no search box in the sidebar', async ({ page }) => {
  await page.goto('/dashboard')
  await expect(page.getByTestId('sidebar-search')).toBeVisible({ timeout: 15_000 })
  await page.getByTestId('view-mode-parent').click()
  await expect(page.getByTestId('nav-link-foraeldrevisning-skema')).toBeVisible()
  await expect(page.getByTestId('sidebar-search')).toHaveCount(0)
})
