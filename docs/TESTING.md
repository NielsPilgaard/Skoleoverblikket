---
title: 'Testing Strategy'
description: >-
  Two-layer test strategy — tUnit/Testcontainers API integration tests and
  Playwright e2e — what belongs in each layer, non-brittle rules, and what's
  explicitly skipped and why.
status: 'Living'
purpose: Reference before writing any test — determines which layer a test belongs in and what patterns keep it from becoming a maintenance burden.
---

# TESTING.md — Testing strategy

## Philosophy

Test behavior, not implementation. A test should break when product behavior breaks — not when a method is renamed or a service is extracted. This keeps tests maintainable and makes the 30-minutes-fixing-tests-per-PR problem go away.

- **Don't test**: "does `SchemaService.AssignLesson()` call `_repo.Save()`"
- **Do test**: "when an admin assigns a teacher to a time slot that conflicts, the API returns 409 with conflict details"

---

## Two layers

### 1. API integration tests (tUnit + WebApplicationFactory + Testcontainers)

The primary and highest-value test layer. Spin up the full ASP.NET Core pipeline against a real PostgreSQL instance via [Testcontainers for .NET](https://dotnet.testcontainers.org/). Test HTTP in → HTTP out.

**Framework**: [tUnit](https://tunit.dev/) (not xUnit), with `TUnit.AspNetCore`. tUnit is built on `Microsoft.Testing.Platform` with async-first design and source-generated test discovery. The version is pinned in the test project's `.csproj`.

**How isolation works:**

- One `ApiFactory` (a `TestWebApplicationFactory<Program>`) per test session, shared via `[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]`. It starts the PostgreSQL, Silo (S3) and stripe-mock containers once.
- Each test isolates itself by creating its own school with a fresh `Guid` tenant id (`TestDataBuilder.CreateSchoolAsync`) and sending it in the `X-Test-TenantId` header. `TestAuthHandler` reads `X-Test-TenantId`, `X-Test-Roles` and `X-Test-Subject`, so each `HttpClient` carries its own identity.
- Tests run in parallel by default. Because the database is shared, never assert on data outside your own tenant (e.g. global row counts). A test that must touch every school (retention jobs, notices to all schools) gets `[NotInParallel(nameof(MyTests))]`. The key only keeps tests with the same key apart, so a test that breaks when every school is touched needs that key too: the AI budget tests share `SchoolRetentionTests`, which deletes old AI usage.
- Emails sent during the session land in `factory.Emails`; filter by an address unique to your test.

**Critical footgun**: tUnit assertions do not execute until awaited. `Assert.That(x).IsEqualTo(1)` without `await` silently passes. Always `await Assert.That(...)`.

**No snapshot testing.** Assert on the fields that matter explicitly; there is no Verify package or `.verified.txt` files.

**Why this layer catches what matters most:**

- Tenant scoping correctness — the single most critical invariant in the system
- Auth/JWT enforcement
- Schema conflict detection logic
- EF Core query behavior (global query filters, includes, projections)
- Serialization and ProblemDetails error shape

**Location**: `api/tests/Skoleoverblikket.Api.IntegrationTests/`

**Example scope**: one test class per feature area (`ConflictDetectionTests`, `StaffInvitationTests`, `VacationRegistrationTests`), not one per controller or service.

**Local tools** (`api/tools/`) have the command line as their public interface, so they are tested through it: `PseudonymizeTests` runs the tool as a process on made-up files and checks the output. Never use a real school's file, or the pseudonymiser's output, as a fixture.

### 2. Playwright e2e tests (critical flows only)

For user flows that span frontend + backend and where a broken UI is a broken product. Target the flows a non-technical user would hit and not know how to recover from.

**Covered flows** (one spec per flow in `web/tests/e2e/`), among others:

- Signup, login, password reset and the school setup wizard
- Staff invitation, board member invitation and "Vis som" role switching
- Schedule views (each lesson shows once, under the right weekday)
- Schema builder: adding, editing and deleting a lektion, a double-booked lærer as a conflict and its fix, and the lektion on the lærer's and lokale's schedule and on `/mig/skema` at phone width
- Ferieindmelding: opening a window, a parent registering a week (in Danish time), the answer on the admin's detail page, and no saving after the window closes
- SFO week plan: staffing a vagt, describing the week's activity, and the same on the print view
- Stå mål med: a scheduled fag with its hours, for the admin and for a bestyrelsesmedlem
- Årsrul: renaming, archiving and creating klasser, touching only the test's own klasser
- Billing: the trial with every module on, "Abonner" reaching Stripe Checkout, and a parent using the parent pages
- Fravær and vikardækning
- The migrate CLI (`web/scripts/migrate`), run as a process: login with a code, plan, apply and no changes the second time, the wrong-school stop, file checks, the git guard and the Excel template
- Files, calendar, links, Klassechat, CSV import and the admin dashboard
- Phone navigation: the bottom bar and Mere for every role, with no sideways scroll on the tab pages

**Location**: `web/tests/e2e/`

Specs named `*.mobile.spec.ts` run only in the `mobile` project (360×780, touch); every other spec runs only in `chromium` at desktop size.

**Run against**: real frontend + real API, using the Aspire dev stack with a seeded test database. No mocking, with seven exceptions, all with `page.route`:

- `deploy.spec.ts` stubs the maintenance container's 503 + `X-Maintenance` answer, because that container runs only in production. It tests how the web app waits out a deploy, not the API.
- `weekplan-lesson-editor.spec.ts` aborts, delays or holds single requests to act as a dropped or hanging connection, which the real API can't produce on demand. It never fakes a response, and it checks that the teacher's text and files aren't silently lost.
- `billing.spec.ts` stubs the `checkout.stripe.com` page the admin is sent to. The API still creates the Checkout session: against Stripe's test mode in the Aspire stack, and against stripe-mock in the Compose stack CI uses.
- `schema-import.spec.ts` stubs the import's answer, and shows the import button as if an API key were set. The language model costs money per call, can answer differently each time, and needs a key CI doesn't have. The real endpoint, with only the model stubbed, is covered by `SchemaImportTests` in the API. Its test of a scanned PDF runs the real Tesseract and pdftoppm. It is skipped where they aren't installed, which is normal on Windows, but CI sets `REQUIRE_OCR` so it can't be skipped there.
- `migration-help.spec.ts` answers the public site's demo and migration requests itself and checks what the form sent. The endpoint allows 5 requests per 15 minutes per address, so a few reruns would fail the tests. The real endpoint is covered by `DemoRequestTests` in the API.
- `signup.spec.ts` stubs the CVR lookup, both when it answers and when it's down. The real register allows 50 lookups a day, so a few runs would use them up. The real endpoint is covered by `CompanyLookupTests` in the API.
- `agreement.spec.ts` stubs the agreement status, as if the school had accepted version 1.2. A school that signs up in the test has always just accepted the current version. The acceptance itself is a real request.

**How to run:**

Playwright reuses a stack that is already running. Without one it starts Aspire, and stops it again when the run ends, so every run pays the stack's start-up. For a fast loop, keep the stack up in its own terminal and run only the spec you're working on:

```bash
aspire run                                # once, in its own terminal; leave it running
cd web && npx playwright test sfo         # one spec (a file-name match), reuses the stack
cd web && npm run test:e2e                # the whole suite, before you push
```

---

## What is explicitly skipped

| Layer                                                | Reason                                                                                                        |
| ---------------------------------------------------- | ------------------------------------------------------------------------------------------------------------- |
| Unit tests on services/repos with mocked `DbContext` | Mocks bypass the EF Core global query filter — the exact invariant that matters most. Tests pass, prod leaks. |
| React component tests (RTL, Vitest)                  | High maintenance for low signal at this app's complexity. Covered by Playwright flows.                        |
| Contract/consumer-driven tests                       | Overkill for a monorepo where API and client are co-deployed.                                                 |

---

## Non-brittle rules

These rules are what keep tests from becoming a maintenance burden:

1. **No mocking `DbContext` or `ITenantContext`** — always use a real test DB via Testcontainers. Spin-up takes ~5s and is worth it.
2. **No testing private or internal methods** — only test via public HTTP endpoints (API) or rendered UI (Playwright).
3. **Playwright selectors must use `data-testid` attributes** — never CSS classes or DOM structure. Tailwind class names change; `data-testid` values are stable contracts.
4. **One test file per feature flow**, not per class — `schema-builder.test.ts`, not `SchemaController.Tests.cs`.
5. **Arrange test data via the API** where an endpoint exists — this keeps tests resilient to schema changes. For data the API can't create, `TestDataBuilder` resolves the owning feature service from `factory.Services` and calls its create method, never `db.Add(new Entity { ... })` (see [AGENTS.md](../AGENTS.md#encapsulation-thin-controllers-feature-services)).

---

## What warrants a test

Write a test when:

- The feature involves a flow a user would be blocked on if it broke silently (schema creation, login, billing)
- The feature has a correctness invariant that is non-obvious (tenant isolation, conflict detection, billing state)
- The feature has failed before or is known to be fragile

Do not write a test for:

- CRUD endpoints with no business logic
- UI layout or styling
- Internal helper methods

---

## CI

Every PR runs:

1. API integration tests (Testcontainers spins PostgreSQL ephemerally — no shared state)
2. The full Playwright suite against the Docker Compose stack (`infrastructure/docker/docker-compose.staging.yml`), with images built from the PR's code (`.github/workflows/e2e.yml`)

After merge, the Staging workflow runs the same suite against the images CI published for that commit, and only deploys if it passes.

After each deploy, a read-only smoke test (`web/tests/smoke/smoke.spec.ts`) logs in to production as the smoke school's admin. It opens a ugeplan, a schema in the schema builder, `/mig/skema`, `/sfo`, `/ferieindmelding` and `/abonnement`, and fails if a page doesn't load or an API call fails. A failure rolls the deploy back ([task 44](../tasks/completed/44-auto-rollback.md)).

PRs do not merge if tests fail.
