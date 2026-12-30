---
title: 'E2E coverage for critical flows'
purpose: 'Close the gaps in Playwright coverage so that a green Staging run means the flows schools depend on still work.'
description: >-
  The e2e suite has 26 specs, but the schema builder (the core product),
  ferieindmelding, SFO, stå-mål-med, class rollover and the Stripe checkout
  start have no flow test. Add one spec per flow, ranked by how badly a silent
  break would block Hanne, and widen the read-only prod smoke test to open the
  same pages. Goal: deploying without manually clicking through the app.
status: 'In review'
---

# E2E coverage for critical flows

## TL;DR

- Staging runs the whole Playwright suite before every deploy ([TESTING.md](../docs/TESTING.md#ci)), and [task 44](completed/44-auto-rollback.md) rolls back a deploy whose smoke test fails. Both only catch what the tests exercise.
- Untested today: **schema builder** (creating a lektion, the conflict warning), **ferieindmelding** end to end, **SFO** week plan, **stå-mål-med**, **class rollover** and **billing** (Stripe checkout start). Each is a flow Hanne can't recover from on her own if it breaks.
- Add one spec per flow (Phases 1–3), then widen the prod smoke test to open the same pages read-only (Phase 4).
- Size M. Owner: Agent. Do it before the refactors in [79](79-architecture-deepening-round-1.md), [73](73-shared-ui-components-round-2.md) and [74](74-back-navigation-restores-state.md), which touch these pages.

## Built so far / Next

**Built 2026-12-10** (branch `feat/81-e2e-critical-flows`): all four phases. Every new spec passed `--repeat-each=5` locally. PR e2e and every other PR check passed on [#193](https://github.com/NielsPilgaard/Skoleoverblikket/pull/193) (2026-12-10). Left: merge, green Staging on `main`, then watch the first prod smoke run after the deploy.

- **Bugs fixed on the way:**
  - The parent ferieindmelding page turned each date into a string with `toISOString()`, so in Danish time every ticked week was saved as the Sunday before (and in day mode every day shifted back one). The admin saw the wrong week number. `vacation-registration.spec.ts` runs in `Europe/Copenhagen` so CI catches it too.
  - The SFO cell dialog kept the vagt as it was when opened, so a medarbejder Hanne added didn't show in the dialog and stayed in the picker. The dialog now reads the refetched vagt. `sfo.spec.ts` fails without the fix.
- **Found, not fixed** (outside this task; each needs its own change):
  - Deleting a klasse whose schema has its own time slots fails with a 500: `FK_TimeSlots_Classes_ClassId` has no cascade. Hanne hits this from the Klasser page. Needs a migration.
  - `PUT /classes/:id/schemas/:id/slots` without `teacherId` returns a 500 instead of a 400: `[Required]` on a non-nullable `Guid` doesn't reject a missing value. The UI always sends a lærer. Fixed for people in [106](106-project-lessons.md): an empty list is a 400.
  - Årsrul renames klasser but leaves their klassetrin, so after the roll a "5.a" is still measured as 4. klasse in stå-mål-med. Product decision whether the roll should bump it.
- **Choices to check:**
  - The ferieindmelding window is created through the API, not the create dialog: its calendar (react-day-picker) can't be driven by `data-testid`. Opening, registering, the detail page and closing go through the UI.
  - Phone check on `/mig/skema`: the page and `app-main` don't scroll sideways, but the week table scrolls inside its own box (227 px at 390 px width; the spec now runs in the 360 px mobile project, `schema-builder.mobile.spec.ts`). Every schedule view does this today (`StaffSchedulePage`, `RoomSchedulePage`, parent `ParentSchemaPage`). The spec accepts it. A day-by-day phone layout would be its own task.
  - The phone check uses the seeded admin as the lærer, since `/mig/skema` shows the logged-in user. Conflict checks use new lærere only, so runs can't collide.
  - SFO: week notes are one value per school and week, so the spec fills its own vagt (created at a random time, deleted afterwards) instead of the notes.
  - Stå mål med compares the hours on screen with the API's coverage response rather than hard-coding them: the annual hours depend on the school's holidays. The arithmetic is covered by integration tests.
  - Årsrul: the page suggests a new name for every klasse, so the spec puts every row it didn't create back to its current name, and checks the confirm dialog says "omdøber 1 klasse, arkiverer 1 klasse og opretter 1 ny klasse" before confirming. A broken reset stops the test there, before anything is renamed.
  - Billing: the staging Compose stack now runs `stripe/stripe-mock` (same version as the integration tests) and points `Stripe__ApiBase` at it, so "Abonner" creates a Checkout session without reaching Stripe. Locally the Aspire stack uses Stripe's test mode. Only the `checkout.stripe.com` page is stubbed with `page.route`.
  - The parent-module check reuses the existing parent login and checks a lektion on `/foraeldrevisning/skema`, whose data comes from endpoints behind the Forældremodul.
  - Smoke test: besides each page's "loaded" test id, it fails on any `/api/` response of 400 or more while it opens the new pages. Checked locally against Debugskolen: no errors, about 7 s for the five pages.

## Why now

Deploys feel risky because a green pipeline doesn't prove that the main flows work. The suite covers login, invitations, fravær, vikar, files, calendar, Klassechat, import and the ugeplan, but nothing creates a lektion in the schema builder, which is what schools buy the product for. Integration tests cover the conflict rules in the API. Nothing checks that the builder UI calls the API and shows the result.

## Rules

Follow [TESTING.md](../docs/TESTING.md): one spec per flow, `data-testid` selectors only (add them where missing, also in components), arrange data through the API (`api()` in [parents.ts](../web/tests/e2e/parents.ts)), no `page.route` fakes except the Stripe redirect target in Phase 3. Each test creates its own data with unique names, so tests can run in parallel against the shared Debugskolen tenant without depending on each other.

Before merging, run each new spec with `--repeat-each=5` locally. A flaky test erodes trust in a green run as much as a missing one.

## Phase 1: Schema builder (`schema-builder.spec.ts`)

Highest value. Admin flow on `/klasser/:classId/skema/:schemaId` ([SchemaBuilderPage.tsx](../web/src/pages/SchemaBuilderPage.tsx)):

- [x] Arrange via API: a class, a fag, two lærere, a lokale and a schema.
- [x] Add a lektion through the UI (fag, lærer, lokale, time slot). It shows in the builder, and after a reload it is still there.
- [x] The same lektion shows in the teacher's schedule (`/medarbejdere/:id/skema`) and the room's schedule (`/lokaler/:roomId/skema`).
- [x] Conflict: in a second class, put the same lærer in the same slot. The conflict warning shows and names the lærer. Fixing it (picking the other lærer) clears the warning.
- [x] Edit and delete a lektion. Both survive a reload.
- [x] Phone width: the teacher's `/mig/skema` shows the lektion at phone width without horizontal scrolling (staff views must work on a phone).

## Phase 2: Seasonal and daily admin flows

These break unnoticed because they're used once a season, and then a whole school notices at once.

- [x] **`vacation-registration.spec.ts`**: admin creates a window (weeks), opens it, parent registers their child for a week ([parents.ts](../web/tests/e2e/parents.ts) `createParentLogin`), admin sees the answer on the detail page, closes the window, and the parent can no longer submit. Remember the SFO rule: SFO holidays follow ferieindmelding, not the school's Ferie/Lukkedag.
- [x] **`sfo.spec.ts`**: admin fills the SFO week plan, it shows in every view that reads it (check [FEATURES.md](../docs/FEATURES.md) for which roles see it), the print view (`/udskriv/sfo`) renders.
- [x] **`staa-maal-med.spec.ts`**: with a schema from the Phase 1 arrange helper, the coverage page shows the fag with hours, and the board view (`/bestyrelse/staa-maal-med`) shows the same.
- [x] **`class-rollover.spec.ts`**: roll a test class over to the next school year ([ClassRolloverPage.tsx](../web/src/pages/ClassRolloverPage.tsx)) and check the result the page promises (read the page first; don't guess the rules). Use only classes the test created, never Debugskolen's seeded classes.

## Phase 3: Billing (`billing.spec.ts`)

- [x] `/abonnement` renders the trial/subscription state.
- [x] "Betal" starts Stripe Checkout: assert the redirect goes to `checkout.stripe.com` and stub that target with `page.route`. No e2e against Stripe itself (Stripe's test mode is covered by [STRIPE_LOCAL.md](../docs/STRIPE_LOCAL.md) manually). If [62](62-stripe-to-alunta.md) ships first, test the Alunta redirect instead.
- [x] A parent-module page is reachable for a parent when the module is on. A broken module gate locks every parent out.

## Phase 4: Wider prod smoke test

Staging catches code regressions. The smoke test after deploy ([smoke.spec.ts](../web/tests/smoke/smoke.spec.ts)) catches what only prod has: config, real data, migrations. Extend it, **read-only**, on the smoke school:

- [x] Open a schema in the schema builder (no edits) and check that lektioner render.
- [x] Open `/mig/skema` or a teacher's schedule, `/sfo`, `/ferieindmelding` and `/abonnement`, and check each renders its main `data-testid` without an error message.
- [x] Keep trace, video and screenshot off ([task 44](completed/44-auto-rollback.md) §4: traces would hold the smoke user's JWT in a public repo).
- [x] Keep the whole smoke run under 1 minute, so the watch window in task 44 isn't stretched.

## Done when

- All new specs pass in PR e2e and Staging, and each passed `--repeat-each=5` locally.
- [TESTING.md](../docs/TESTING.md) "Covered flows" lists the new flows.
- `/verify` and `/test` pass.
