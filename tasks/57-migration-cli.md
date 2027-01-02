---
title: 'Migration CLI og agent-drevet flytning'
purpose: 'Make free migration help (task 56) cheap to repeat: a typed CLI that applies a reviewed migration file to a school through the public API, and later an EU-LLM agent that drafts that file from the school''s exports.'
description: >-
  A `migrate` CLI in web/scripts/migrate, built on the generated API client.
  Input is one migration.json per school (JSON Schema in the repo, filled from
  an Excel template or drafted by an agent). Commands: validate, plan, apply,
  each logging in by Keycloak device grant in-process. Idempotent, never
  deletes, never touches students or parents. Phase 2 adds `migrate draft`
  using the EU LLM, run locally against an offline state snapshot, with only
  the human able to run apply.
status: 'Phase 1 built 2027-01-01, the rest deferred 2027-01-02'
---

# Migration CLI og agent-drevet flytning

## TL;DR

[Task 56](56-free-migration-help.md) promises free migration help. Done by clicking through the UI, a school costs hours. This task turns the work into **draft → plan → apply**. Someone fills in a `migration.json` (by hand via an Excel template now, by an agent later). `migrate plan` shows what will be created. `migrate apply` creates it through the normal admin API, logged in as the school's `support+<slug>` user. The file is the contract: the agent phase only adds a new way to draft it. Apply, review and the safety rules stay the same.

## Built so far / Next

**Phase 1 built 2027-01-01** (branch `feat/57-migration-cli`): `npm run migrate -- template | from-xlsx | validate | plan | apply` in [web/scripts/migrate](../web/scripts/migrate/), the Keycloak client, the [runbook](../docs/MIGRATION_HELP.md#the-migrate-cli) and `migrate-cli.spec.ts`.

**The rest is deferred (Niels, 2027-01-02)** until a school that doesn't use Untis asks us to move it. We'd rather schools switch on their own, in the app ([114](114-drop-your-files-and-switch.md)). Left for then:

- [ ] Create `skoleoverblikket-cli` in production, turned off ([steps](../docs/DEPLOYMENT.md#migration-cli-login)).
- [ ] The first real migration. `plan` and `apply` have only run locally.

Choices made while building, which replace the decisions below where they differ:

- **A lektion has one `staff[]` list**, not `teachers[]` and `aide`. 106 removed the difference the day after that decision.
- **The slug comes from our login**, `support+<slug>@…`. Schools have no slug in the app, so the API can't return one. For any other login, `school` is its whole email. The school's name from the API is printed next to it.
- **No phone numbers or descriptions in the file.** D3 doesn't list them, and the school can add them itself.
- **What the file leaves out stays as it is**, also the lokale of a lektion. Lektioner only the school has are counted in a note.
- **A conflict inside the file is a warning, not an error.** Until [94](94-hold-across-classes.md), klasser that share a lektion always look like one.
- **Someone at the school with the same name and no e-mail** as a person with an e-mail in the file stops the plan. They may be the same person.
- **The client is off between migrations**, and off in the production Keycloak image. A public client with device grant can be used to phish an administrator.
- **The practice run uses a practice school**, not Debugskolen, where the e2e tests leave several fag with the same name.
- **No `tsx`.** Node runs the files directly. The generated API client now imports with `.ts` extensions so that works.

## Context

- [scripts/seed-data.ps1](../scripts/seed-data.ps1) already drives the live API with a password grant and hand-written calls. It's not idempotent, and it breaks silently when the API changes.
- `web/` already has the generated hey-api client (`src/api/generated`) and the `xlsx` package.
- Endpoints a migration needs, all admin-only and tenant-scoped: `PUT /api/v1/time-slot-template`, rooms, courses (`UpsertCourseRequest`), staff, classes, `POST /api/v1/classes/{id}/schemas`, `PUT .../schemas/{id}/slots` (`UpsertSlotRequest`: time slot, weekday, course, **one** teacher, optional room, optional aide), `GET .../conflicts`. Bulk imports exist for staff, rooms and classes (`/api/v1/imports/...`).
- Keycloak clients: `skoleoverblikket-web` (public, direct access grants on), `-api`, `-admin`. None has device grant enabled.
- [ai-data-boundary](../docs/adr/ai-data-boundary.md): personal data may only go to the EU zone (prod, OVH, Scaleway Generative APIs LLM). Never to GitHub or Claude. Agents with code access run only in GitHub Actions, which is the public zone, so **an agent that sees school data can't run there**.
- Staff names and e-mails in a schema export are personal data. Low sensitivity, but in scope.

## Decisions

- **D1 — TypeScript in `web/scripts/migrate/`, on the generated client.** Not PowerShell. An API change then becomes a `tsc` error in CI instead of a failed migration at a customer. New `tsconfig.scripts.json`, included in `npm run build`. Run with `npm run migrate -- <command>` (via `tsx`).
- **D2 — `migration.json` is the contract.** A JSON Schema (`manifest.schema.json`) in the repo, with TS types generated from it. Everything that drafts (human, converter, agent) writes this file. Everything that applies reads it. Records are matched by **natural keys**, not IDs: room/course/class by name, staff by e-mail, time slots by start time, schema by class + name, slot by class + schema + weekday + start time. A staff record without an e-mail is matched by name only when that name is unique both in the manifest and among the school's staff. If a name is ambiguous (two "Anne Hansen" in either place), `validate` and `plan` stop and list it, and `apply` refuses to run until the operator maps it by hand (adds the e-mail in the manifest).
- **D3 — Contents follow task 56 D2, enforced by the schema.** `timeSlotTemplate`, `rooms`, `courses`, `staff`, `classes`, `schemas[] { class, name, startDate?, endDate?, slots[] { weekday, start, course, teachers[], room?, aide? } }`. No fields for students, parents, CPR or addresses, and `additionalProperties: false` everywhere. The tool can't carry child data even by mistake.
- **D4 — Login with Keycloak device grant, per command.** New public client `skoleoverblikket-cli` with only *OAuth 2.0 Device Authorization Grant* enabled. There is no separate `login` command: every command that calls the API (`plan`, `apply`) starts the device grant itself, prints a code, the operator approves it in the browser as `support+<slug>@skoleoverblikket.dk`, and the token lives only in that process's memory until it exits. The browser keeps the Keycloak session, so approving the next command is one click. Nothing is written to disk (no passwords, no tokens), no password grant, and it still works if Keycloak MFA comes later. `validate` checks references against the school only when given `--state` (phase 2) or when it can log in the same way.
- **D5 — Wrong-school guard.** `plan` and `apply` print the school's name and slug from the API. `apply` requires `--school <slug>`, which must match the logged-in tenant and the manifest's `school` field. If any of the three differ, it stops.
- **D6 — Plan/apply, idempotent, never deletes.** `plan` reads current state and prints `+ opret`, `~ ret`, `= uændret` per record. `apply` runs the plan in dependency order (template → rooms → courses → staff → classes → schemas → slots) and stops at the first error. Running it again after a fix continues safely. Done means `plan` shows 0 changes. Deleting is done in the UI by a human, never by the tool.
- **D7 — No invitations.** Staff are created without invitations. The school decides when its staff get mail. The hand-over email (task 56 D6) tells them how.
- **D8 — Data stays off the repo, and in the EU.** Manifests and source files live in `~/skoleoverblikket-migrations/<slug>/`, on an EU-based workstation, excluded from any sync or backup that isn't EU-based (same rule as task 56 runbook step 3). The CLI refuses to read a manifest inside the git working tree, and `*.migration.json` is git-ignored as a backstop. The only manifest in the repo is `web/scripts/migrate/fixtures/eksempelskolen.migration.json` with made-up data: `.gitignore` re-includes exactly that path (`!web/scripts/migrate/fixtures/eksempelskolen.migration.json`), and the CLI's in-repo guard allows exactly that path and still rejects every other manifest in the working tree.
- **D9 — Only the normal admin API.** No superadmin bypass, no migration-only endpoints. If a step lacks an endpoint, add a normal admin endpoint through the feature's service ([AGENTS.md](../AGENTS.md#encapsulation-thin-controllers-feature-services)), so the UI benefits too.
- **D10 — Converters on the second occurrence.** A deterministic converter (`migrate from-skoleplan <csv>`, etc.) is written only once two schools have sent the same format. The first one is filled in by hand via the template.

## Scope — phase 1 (now)

### 1. Keycloak

- [x] Realm JSON ([Skoleoverblikket-realm.json](../infrastructure/keycloak/realms/Skoleoverblikket-realm.json)): client `skoleoverblikket-cli`, public, `oauth2.device.authorization.grant.enabled: true`, standard flow / direct access grants off, same `tenant`/`roles` scopes as `-web`.
- [ ] Prod: same client created by hand in the admin console. Steps go in [DEPLOYMENT.md](../docs/DEPLOYMENT.md).

### 2. CLI — `web/scripts/migrate/`

- [x] `manifest.schema.json` + generated types. `school`, `sourceSystem` and `notes` at the top level.
- [x] Commands:
  - `template <out.xlsx>`: writes the Excel template, one sheet per section, Danish column names, an example row per sheet.
  - `from-xlsx <in.xlsx> <out.migration.json>`: template → manifest.
  - `validate <file>`: schema + references (every slot's course/teacher/room/class exists in the file or in the school) + weekday/time sanity + **conflicts inside the file** (same teacher/room/aide at the same time), all reported before anything is sent.
  - `plan <file>`: D6 diff, plus a summary line ("12 klasser, 31 medarbejdere, 412 lektioner").
  - `apply <file> --school <slug>`: D5, D6. Prints progress and finishes by running `plan` (expect 0) and fetching `GET .../conflicts` per schema.
- [x] Errors from the API (ProblemDetails) are printed with the manifest path that caused them (`schemas[3].slots[17]`).
- [x] `web/scripts/migrate/fixtures/eksempelskolen.migration.json`: made up, ~3 classes, used by the smoke test.

### 3. Runbook

- [x] `docs/MIGRATION_HELP.md` (from task 56): steps 4–5 become `template` → fill → `validate` → `plan` → `apply`. Add a "first time on a new machine" box (`npm install`, then `npm run migrate -- plan <fixture>` to see the device login once) and a **practice run** against local Aspire: apply the fixture to Debugskolen, then `plan` shows 0 changes.

### Testing

- No new test layer ([TESTING.md](../docs/TESTING.md)). API drift is a `tsc` error (D1). New or changed endpoints (D9) get integration tests the normal way.
- The practice run in the runbook is the CLI's smoke test. Run it before each real migration, and in the PR for this task.

## Phase 2 — agent-drafted migrations (deferred)

**Trigger**: the hours log from task 56 shows migrations taking more than about one day a week, or the same format arrives too varied for converters (D10).

- **`migrate draft <files...> -o <out.migration.json>`**: extracts text locally (xlsx/csv as tables, PDF via text extraction), sends it with `manifest.schema.json` as structured output to the **EU LLM** (Scaleway Generative APIs, already approved in the ADR; GLM 5.3 / GLM 5.3 Flash or DeepSeek V4.1 Flash, test which drafts best), and writes the manifest plus a `draft-notes.md` listing everything the model was unsure of (unknown abbreviations, double-teacher lessons, missing rooms).
- **Human gate unchanged**: `validate` → `plan` → read the notes → `apply`. The agent never runs `apply`.
- **Where it runs**: on the operator's machine, never in GitHub Actions (public zone), never via Claude ([ai-data-boundary](../docs/adr/ai-data-boundary.md) decision 8). The exports go through the local pseudonymiser ([102](completed/102-local-pseudonymizer.md)) before the EU LLM sees them, and `restore` maps its draft back to real names.
- **Agent loop, not just one call**: the agent may run `validate` and `plan` itself and fix its own draft until both are clean. It may not run `apply`, and this is enforced, not just asked for:
  - The human runs `migrate snapshot --school <slug> -o state.json` (device login, GET only) and hands the agent that file. The agent runs `validate`/`plan` with `--state state.json`, offline.
  - The agent's tool allowlist permits only `npm run migrate -- validate|plan … --state …`. `apply`, `snapshot` and any other command are denied.
  - The agent's process has no credentials and no network route to the API or Keycloak (only to the EU LLM). Device-grant tokens only ever exist inside a command the human started and approved in the browser, so no write-capable token can reach the agent's execution context.
  - Only the human runs `apply`.
- **Converge with [task 25](25-schema-import.md)**: if the drafting prompt and schema live server-side as an admin endpoint (`POST /api/v1/imports/schema-draft`, EU LLM, returns a manifest), the same code serves the CLI now and the school's own self-service import later. At that point "free help" costs us almost nothing. Decide when phase 2 starts.

## Decided (Niels, 2026-12-29)

- **Build [106](106-project-lessons.md) part 1 (several teachers per lektion) before using the CLI.** The manifest has `teachers[]`, main teacher first. No guessing that a second teacher is an aide, and no manual list.

## Defaults (not discussed with Niels)

- Use Node's built-in type stripping if CI and the operator's machine run Node 23.6 or newer. Otherwise `tsx` as a devDependency.
