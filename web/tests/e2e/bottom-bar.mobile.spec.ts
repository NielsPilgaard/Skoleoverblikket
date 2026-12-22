import { test, expect, type Page } from '@playwright/test'
import { api } from './parents'

// Phones navigate with a bottom bar: four tabs for the role and Mere, a sheet with every other
// page and a page search. The seeded admin is a superadmin, so "Vis som" shows the other roles.
// That choice lives in memory only: after switching, move by clicking, never page.goto.

async function expectNoSidewaysScroll(page: Page) {
  await page.waitForLoadState('networkidle')
  const main = page.getByTestId('app-main')
  expect(await main.evaluate((el) => el.scrollWidth - el.clientWidth), page.url()).toBeLessThanOrEqual(0)
  expect(
    await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth),
    page.url()
  ).toBeLessThanOrEqual(0)
}

/** Each tab is there in order, opens its page, and is the one marked current. */
async function expectTabs(page: Page, routes: (string | RegExp)[]) {
  const bar = page.getByTestId('bottom-bar')
  const tabs = bar.locator('[data-testid^="bottom-bar-tab-"]')
  await expect(tabs).toHaveCount(routes.length)
  for (const [i, route] of routes.entries()) {
    const tab = tabs.nth(i)
    const path = (await tab.getAttribute('href')) ?? ''
    if (typeof route === 'string') expect(path).toBe(route)
    else expect(path).toMatch(route)
    await tab.click()
    await expect(page).toHaveURL(new RegExp(`${path}$`))
    await expect(tab).toHaveAttribute('aria-current', 'page')
    await expectNoSidewaysScroll(page)
  }
}

async function viewAs(page: Page, role: 'staff' | 'parent' | 'board') {
  await page.getByTestId(`view-mode-${role}`).click()
  // Out of the way of the sheet's search field.
  await page.getByTestId('view-mode-toolbar-collapse').click()
}

test('admin: tabs, Mere with search and recent pages, Escape returns focus', async ({ page }) => {
  await page.goto('/dashboard')
  await expect(page.getByTestId('bottom-bar')).toBeVisible({ timeout: 15_000 })
  await page.getByTestId('view-mode-toolbar-collapse').click()

  await expectTabs(page, ['/dashboard', '/vikardaekning', '/kalender', /^\/(beskeder|klasser)$/])

  // Mere lists the pages that aren't tabs, the account links and Log ud.
  const more = page.getByTestId('bottom-bar-more')
  await more.click()
  await expect(more).toHaveAttribute('aria-expanded', 'true')
  const sheet = page.getByTestId('more-sheet')
  await expect(sheet).toBeVisible()
  await expect(sheet.getByTestId('nav-link-medarbejdere')).toBeVisible()
  await expect(sheet.getByTestId('nav-link-dashboard')).toHaveCount(0)
  await expect(sheet.getByTestId('nav-link-min-konto')).toBeVisible()
  await expect(sheet.getByTestId('more-logout')).toBeVisible()

  // Search filters to matching pages; Enter opens the first and closes Mere.
  await sheet.getByTestId('more-search').fill('ferie')
  await expect(sheet.getByTestId('nav-link-ferieindmelding')).toBeVisible()
  await expect(sheet.getByTestId('nav-link-medarbejdere')).toHaveCount(0)
  await sheet.getByTestId('more-search').press('Enter')
  await expect(page).toHaveURL(/\/ferieindmelding$/)
  await expect(sheet).toBeHidden()
  await expect(more).toHaveClass(/text-brand-700/)

  // Other words for a page find it too, tabs included.
  await more.click()
  await sheet.getByTestId('more-search').fill('sygemelding')
  await expect(sheet.getByTestId('nav-link-vikardaekning')).toBeVisible()
  await sheet.getByTestId('more-search').fill('xyzzy')
  await expect(sheet.getByTestId('more-search-empty')).toHaveText('Intet matcher')
  await page.keyboard.press('Escape')
  await expect(sheet).toBeHidden()
  await expect(more).toBeFocused()

  // Ferietilmelding shows under "Senest besøgt" once we're elsewhere.
  await page.getByTestId('bottom-bar-tab-kalender').click()
  await more.click()
  await expect(sheet.getByTestId('more-recent').first()).toHaveText('Ferietilmelding')
  await sheet.getByTestId('nav-link-lokaler').click()
  await expect(page).toHaveURL(/\/lokaler$/)
  await expect(sheet).toBeHidden()
  await expectNoSidewaysScroll(page)

  // The browser's back button closes Mere too.
  await more.click()
  await expect(sheet).toBeVisible()
  await page.goBack()
  await expect(page).toHaveURL(/\/kalender$/)
  await expect(sheet).toBeHidden()
})

test('admin: search finds staff and an elev, and opens the elev contact card', async ({ page }) => {
  await page.goto('/dashboard')
  await expect(page.getByTestId('bottom-bar')).toBeVisible({ timeout: 15_000 })
  await page.getByTestId('view-mode-toolbar-collapse').click()
  const stamp = Date.now()
  const className = `Søg ${stamp}`
  const studentName = `Søgbar Elev ${stamp}`
  const klass = await api<{ id: string }>(page, 'POST', '/classes', { name: className, gradeLevel: 3 })
  const student = await api<{ id: string }>(page, 'POST', '/students', {
    name: studentName,
    classId: klass.id,
    isEnrolledInSfo: true,
  })
  try {
    const more = page.getByTestId('bottom-bar-more')
    const sheet = page.getByTestId('more-sheet')
    await more.click()
    await sheet.getByTestId('more-search').fill('debug admin')
    await expect(sheet.getByTestId('more-record-staff').first()).toContainText('Medarbejder')

    await sheet.getByTestId('more-search').fill(studentName)
    const hit = sheet.getByTestId('more-record-student')
    await expect(hit).toContainText(className)
    await hit.click()
    await expect(page).toHaveURL(new RegExp(`/elever/${student.id}$`))
    await expect(sheet).toBeHidden()
    await expect(page.getByTestId('student-name')).toHaveText(studentName)
    await expect(page.getByTestId('student-class')).toHaveText(className)
    await expectNoSidewaysScroll(page)
  } finally {
    await api(page, 'DELETE', `/students/${student.id}`)
    await api(page, 'DELETE', `/classes/${klass.id}`)
  }
})

test('admin: a question in Mere finds the help article', async ({ page }) => {
  await page.goto('/dashboard')
  await expect(page.getByTestId('bottom-bar')).toBeVisible({ timeout: 15_000 })
  await page.getByTestId('view-mode-toolbar-collapse').click()

  await page.getByTestId('bottom-bar-more').click()
  const sheet = page.getByTestId('more-sheet')
  await sheet.getByTestId('more-search').fill('kan jeg lægge et logo ind?')
  await sheet.getByTestId('more-article-logo').click()
  await expect(sheet).toBeHidden()
  await expect(page.getByTestId('help-article-title')).toHaveText('Sæt skolens logo ind')
  await page.getByTestId('help-article-go').click()
  await expect(page).toHaveURL(/\/indstillinger$/)
})

test('staff: their own four tabs', async ({ page }) => {
  await page.goto('/dashboard')
  await viewAs(page, 'staff')
  await expectTabs(page, ['/mig/oversigt', '/mig/skema', '/fravaer', '/kalender'])

  await page.getByTestId('bottom-bar-more').click()
  const sheet = page.getByTestId('more-sheet')
  await expect(sheet.getByTestId('nav-link-klasser')).toBeVisible()
  await expect(sheet.getByTestId('nav-link-medarbejdere')).toHaveCount(0)
})

test('parent: tabs, and Ferietilmelding through search', async ({ page }) => {
  await page.goto('/dashboard')
  await viewAs(page, 'parent')
  await expectTabs(page, [
    '/foraeldrevisning/ugeplan',
    '/foraeldrevisning/kalender',
    /^\/(beskeder|foraeldrevisning\/fravaer)$/,
    '/foraeldrevisning/kontakt',
  ])

  await page.getByTestId('bottom-bar-more').click()
  const sheet = page.getByTestId('more-sheet')
  await expect(sheet.getByTestId('nav-link-foraeldrevisning-skema')).toBeVisible()
  await sheet.getByTestId('more-search').fill('ferie')
  await sheet.getByTestId('more-search').press('Enter')
  await expect(page).toHaveURL(/\/foraeldrevisning\/ferieindmelding$/)
})

test('board: tabs follow the board pages', async ({ page }) => {
  await page.goto('/dashboard')
  await viewAs(page, 'board')
  const tabs = page.getByTestId('bottom-bar').locator('[data-testid^="bottom-bar-tab-"]')
  await expect(tabs.first()).toHaveAttribute('data-testid', 'bottom-bar-tab-bestyrelse-oversigt')
  const count = await tabs.count()
  await expectTabs(
    page,
    ['/bestyrelse/oversigt', '/bestyrelse/filer', '/bestyrelse/staa-maal-med', '/bestyrelse/links'].slice(
      0,
      count
    )
  )
})
