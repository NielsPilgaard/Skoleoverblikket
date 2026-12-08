import { defineConfig, devices } from '@playwright/test'

const WEB_URL = process.env.PLAYWRIGHT_BASE_URL ?? 'http://localhost:5173'

// Dev default matches the Aspire AppHost user-secrets value for keycloak-admin-password.
// Override with KEYCLOAK_ADMIN_PASSWORD env var in CI.
process.env.KEYCLOAK_ADMIN_PASSWORD ??= 'your-dev-password'

export default defineConfig({
  testDir: './tests/e2e',
  globalSetup: './tests/e2e/global-setup.ts',
  fullyParallel: false,
  workers: process.env.CI ? 4 : 3,
  retries: 1,
  timeout: 60_000,
  use: {
    baseURL: WEB_URL,
    trace: 'on-first-retry',
    storageState: 'tests/e2e/.auth/admin.json',
  },
  projects: [
    {
      name: 'chromium',
      // Playwright's headless shell, in CI too. The runner's full Chrome made every test ~1.6x
      // slower. e2e.yml installs the shell without apt, which sometimes hung for 10+ minutes.
      use: { ...devices['Desktop Chrome'] },
      testIgnore: /\.mobile\.spec\.ts$/,
    },
    {
      // Phone-sized runs of the views that change below lg, such as the bottom bar.
      name: 'mobile',
      testMatch: /\.mobile\.spec\.ts$/,
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 360, height: 780 },
        isMobile: true,
        hasTouch: true,
      },
    },
  ],
  // Start the full Aspire stack before tests if not already running.
  // Set SKIP_ASPIRE=1 to skip (e.g. when the stack is already up in CI or locally).
  webServer: process.env.SKIP_ASPIRE
    ? undefined
    : [
        {
          command: 'aspire run --non-interactive',
          url: WEB_URL,
          timeout: 180_000,
          reuseExistingServer: true,
          stdout: 'pipe',
          stderr: 'pipe',
        },
        {
          // Wait-only entry. The command must outlive the realm import: a process that exits
          // before the URL answers fails the run with "exited early".
          command: 'node -e "setInterval(() => {}, 1 << 30)"',
          url: 'http://localhost:8080/realms/Skoleoverblikket/.well-known/openid-configuration',
          timeout: 120_000,
          reuseExistingServer: true,
        },
      ],
})
