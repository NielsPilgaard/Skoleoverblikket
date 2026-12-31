import { test, expect, type Page } from '@playwright/test'
import { api } from './parents'
import { signUpSchool } from './schools'

// The shared storageState authenticates as an admin, so these cover the admin
// dashboard. Staff-side coverage (landing on /mig/oversigt) lives in the API
// integration tests, which can act as a non-admin staff principal directly.

// page.request does not carry the Keycloak bearer token. Use page.evaluate so the
// fetch runs inside the browser where window.__keycloak (exposed in dev mode) holds it.
// Same pattern as invitation.spec.ts.
async function apiFetch(
  page: Page,
  input: { url: string; method: string; body?: unknown },
): Promise<{ ok: boolean; status: number; body: unknown }> {
  return page.evaluate(async ({ url, method, body }) => {
    const kc = (window as unknown as { __keycloak: { token: string; updateToken: (n: number) => Promise<boolean> } })
      .__keycloak
    await kc.updateToken(30)
    const res = await fetch(url, {
      method,
      headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${kc.token}` },
      body: body ? JSON.stringify(body) : undefined,
    })
    const text = await res.text()
    return { ok: res.ok, status: res.status, body: text ? JSON.parse(text) : null }
  }, input)
}

function vacationWindow(title: string, isOpen: boolean) {
  const inDays = (days: number) => {
    const date = new Date()
    date.setDate(date.getDate() + days)
    return date.toISOString().slice(0, 10)
  }
  return {
    title,
    registrationDeadline: inDays(7),
    careStartDate: inDays(30),
    careEndDate: inDays(37),
    granularity: 'Weeks',
    isOpen,
  }
}

test.describe('Admin dashboard — quick actions and alerts', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/dashboard')
    await expect(page.getByRole('heading', { name: 'Oversigt' })).toBeVisible({ timeout: 15_000 })
  })

  test('quick actions are always shown and navigate to their targets', async ({ page }) => {
    const quickActions = page.getByTestId('dashboard-quick-actions')
    await expect(quickActions).toBeVisible()

    for (const label of ['Klasser', 'Medarbejdere', 'Kalender', 'Importer data']) {
      await expect(quickActions.getByRole('link', { name: new RegExp(label) })).toBeVisible()
    }

    await quickActions.getByRole('link', { name: /Medarbejdere/ }).click()
    await expect(page).toHaveURL(/\/medarbejdere$/)
  })

  test('an open vacation window renders as an alert tile', async ({ page }) => {
    const title = `E2E ferieindmelding ${Date.now()}`
    const created = await apiFetch(page, {
      url: '/api/v1/vacation-registration',
      method: 'POST',
      body: vacationWindow(title, true),
    })
    expect(created.ok, `Create vacation window failed: ${created.status}`).toBeTruthy()

    try {
      await page.goto('/dashboard')
      const tile = page.getByTestId('alert-vacation-window')
      await expect(tile).toBeVisible({ timeout: 15_000 })
      await expect(tile).toContainText(title)
    } finally {
      const windows = await apiFetch(page, { url: '/api/v1/vacation-registration', method: 'GET' })
      const match = (windows.body as { id: string; title: string }[] | null)?.find((w) => w.title === title)
      if (match) {
        await apiFetch(page, { url: `/api/v1/vacation-registration/${match.id}`, method: 'DELETE' })
      }
    }
  })

  test('sidebar Oversigt link points at the admin dashboard', async ({ page }) => {
    const oversigt = page.getByRole('link', { name: 'Oversigt', exact: true }).first()
    await expect(oversigt).toHaveAttribute('href', '/dashboard')
  })
})

test.describe('Admin dashboard — a new school', () => {
  // Other specs open windows in the shared school.
  test.use({ storageState: { cookies: [], origins: [] } })

  test('a closed vacation window gives no alert tile', async ({ page }) => {
    await signUpSchool(page, 'E2E Oversigt Skole', 'e2e-oversigt')
    await api(page, 'POST', '/vacation-registration', vacationWindow('Lukket ferieindmelding', false))

    await page.goto('/dashboard')
    // The numbers come in the same answer as the alerts, so they prove the alerts have loaded.
    await expect(page.getByTestId('admin-dashboard')).toContainText('Færdige skemaer', { timeout: 15_000 })
    await expect(page.getByTestId('alert-vacation-window')).toHaveCount(0)
  })
})
