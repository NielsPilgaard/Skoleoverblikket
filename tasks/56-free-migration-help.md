---
title: 'Gratis flyttehjælp'
purpose: 'Offer free help moving a school''s data from its current system, promoted on the landing page, and record the reversal of the paid-migration decision.'
description: >-
  The PRD and landing page say migration help is a paid add-on (~3.000 kr).
  Make it free: a landing-page section, a request form that reuses the demo
  form, an in-app link from Importer data, and a written process for doing
  the work. No new import tooling. Schema rebuild is done by us; personal
  data about students and parents is pasted in by the school itself.
status: 'Built'
---

# Gratis flyttehjælp

## TL;DR

"Hjælp til overgangen kan købes som tillægsservice" becomes **"Vi flytter jeres data gratis."** The hardest part of switching is rebuilding the schema and master data, and a school stuck on Skoleintra or Docendo won't start a trial if switching looks like a week of typing. We remove that objection. What we build: a landing-page section, a `?emne=flytning` variant of `/book-demo`, a link from `/import` and the setup wizard, and an ADR plus PRD edits. We also write a step-by-step runbook (`docs/MIGRATION_HELP.md`). What we don't build here: parsers for other vendors' exports. The first migrations are done by hand. [Task 57](57-migration-cli.md) adds the `migrate` CLI and, later, agent-drafted migrations.

## Context

- [PRD.md:33](../docs/PRD.md#L33) and [PRD.md:253](../docs/PRD.md#L253): guided migration is a paid consulting service (~3.000 kr), and "do not build automated migration tooling as a free feature". This task reverses the first part and keeps the second.
- [index.astro:160](../site/src/pages/index.astro#L160), audience card "Skoler der vil skifte system": "Hjælp til overgangen kan købes som tillægsservice."
- `/import` ([ImportPage.tsx](../web/src/pages/ImportPage.tsx)) already has paste import for Elever & forældre, Medarbejdere, Klasser, Lokaler and Bestyrelse. Fag and schema have no import. Schema import via AI is [task 25](25-schema-import.md).
- `/book-demo` ([book-demo.astro](../site/src/pages/book-demo.astro)) posts to `DemoRequestController`, which emails kontakt@skoleoverblikket.dk. The email logic sits in the controller.
- A superadmin can't write into a customer tenant: `tenant_id` comes from the JWT, and view-as only changes the UI mode. To do the work for a school, we need a user **in that school's tenant**.
- One Keycloak user per e-mail, tied to one tenant (`CreateStaffUserAsync(..., tenant.TenantId)`). A support login needs its own address per school.
- Exports from other systems: see the table in [PRD.md § Migration from competitors](../docs/PRD.md#migration-from-competitors). No standard exchange format exists. Expect Excel, CSV and PDF.
- Personal data must stay in the EU, and school data never goes to Claude or GitHub ([ai-data-boundary](../docs/adr/ai-data-boundary.md), vendor constraints).

## Decisions

- **D1 — Free, no fine print, for every school that signs up.** Free during the trial too. The trial is when they decide, and that's when the help matters. The guardrail is the scope (D2), not the price.
- **D2 — What "flytte" covers.** We set up: Klasser, Fag, Lokaler, Medarbejdere, ringetider/lektioner and the **weekly schema**, rebuilt from the school's current schema (Excel/PDF/screenshot). The school pastes in **students and parents** itself via `/import`, in a 30-minute video call with us if they like. Not covered: message history, old ugeplaner, fraværshistorik, files. We say so plainly on the form page.
  - Why the split: the schema is the slow part (hours of work) and holds almost no sensitive data (class names, subjects, teacher names/initials). Students and parents are the sensitive part, but paste import takes minutes. So the school keeps child data in its own hands, and we never receive a file of children's CPR numbers or addresses.
- **D3 — How we get access: the school invites us as an administrator.** The school creates a staff member "Skoleoverblikket Support" with e-mail `support+<slug>@skoleoverblikket.dk` and admin rights, using the existing invite. No backdoor, no code. The school can see who has access and remove it. We remove ourselves when done (D6).
  - Zoho Mail delivers `support+<anything>@` to the `support@` mailbox ([Zoho community](https://help.zoho.com/portal/en/community/topic/add-email-with-plus-sign-in-it)). You can't *create* a `+` alias in Zoho, and you don't need to. Precondition: the `support@skoleoverblikket.dk` mailbox (or alias) exists in Zoho. Each school gets its own Keycloak user, because the address is unique.
  - The support user shows up as a medarbejder in teacher pickers, vikar candidates and reports while it exists. Accepted. D6 keeps it short-lived.
- **D4 — Handover of the current schema: e-mail is fine, child data isn't.** The form says: "Send os jeres nuværende skema (Excel, PDF eller skærmbillede). Send ikke elev- eller forældrelister — dem sætter I selv ind." Received files are deleted from the mailbox when the job is done. Never pasted into Claude/ChatGPT.
- **D5 — Request form = demo form with a topic.** `/book-demo?emne=flytning` shows a different heading and an extra field "Hvilket system bruger I i dag?" (free text). No new page or route. Backend: optional `Topic` and `CurrentSystem` on the request. Subject becomes `Flyttehjælp: {skole} (fra {system})`. Since this changes the endpoint's logic, move the email building into `DemoRequestService` ([AGENTS.md](../AGENTS.md#encapsulation-thin-controllers-feature-services)).
- **D6 — Done means checked by the school.** We email: "Skemaet er sat op. Tjek det, og fjern så Skoleoverblikket Support under Medarbejdere." If our user is still there after 14 days, we remind the school. We can't remove it ourselves: nobody can delete their own account.
- **D7 — Name competitors on the page, neutrally.** "Fra fx Skoleintra, Docendo, Skoleplan eller Excel." Naming a competitor makes it comparative advertising under [markedsføringsloven § 21](https://danskelove.dk/markedsf%C3%B8ringsloven/21). Being factual is not enough: it must meet all the § 21 conditions, among them not misleading, objective and documentable, and not discrediting or riding on the competitor's name. "Flyt fra X" names a source system and compares nothing, so it stays within that. No logos, no claims about them.

## Scope

### 1. Docs: reverse the decision

- [x] New ADR `docs/adr/free-migration-help.md` (template in docs-authoring): decision D1–D4, alternative "paid ~3.000 kr" rejected (removes the biggest objection for segments B/C; cost is founder hours, capped by D2). Row in [INDEX.md](../docs/adr/INDEX.md): "Migration help — free, manual, schema by us, child data by the school".
- [x] [PRD.md](../docs/PRD.md): segment B line 33 and the "Migration consulting add-on" paragraph (line 253) become one-line links to the ADR. Keep "do not build automated migration tooling" (tooling is task 25's call, not this one's).
- [x] [PRICING.md](../docs/PRICING.md): one line under Basis: "Gratis flyttehjælp, se ADR."

### 2. Landing page — [index.astro](../site/src/pages/index.astro)

- [x] Audience card text: "Skift fra et gammelt eller dyrt system. Vi flytter jeres skema og stamdata gratis."
- [x] New section between Audience and Pricing, `id="flyttehjaelp"`, `data-testid="migration-section"`:
  - Heading: "Skifter I system? Vi flytter jeres data — gratis"
  - Line: "Fra fx Skoleintra, Docendo, Skoleplan eller Excel. I sender os jeres nuværende skema, vi sætter det op."
  - Three steps (numbered, stacked on phone, three columns from `sm`): **1. Opret skolen** ("Gratis i 30 dage, intet kreditkort.") **2. Send os jeres skema** ("Excel, PDF eller et skærmbillede er nok.") **3. Tjek og gå i gang** ("Vi bygger klasser, fag, lokaler, medarbejdere og ugeskema. I tjekker, at det er rigtigt.")
  - Small print: "Elev- og forældrelister sætter I selv ind på få minutter — vi hjælper gerne over et videoopkald."
  - Button "Få hjælp til at flytte" → `/book-demo?emne=flytning`, `data-testid="migration-cta"`.
- [x] Trust row: no change. Hero: no change (keep one message).
- [x] [features.ts](../web/src/content/features.ts): no new card (it's a service, not a feature, and no sidebar route).

### 3. Request form — [book-demo.astro](../site/src/pages/book-demo.astro)

- [x] Read `emne` from the query string. `flytning` → heading "Få hjælp til at flytte jeres data", intro with what's included and not included (D2), extra field "Hvilket system bruger I i dag?" (`data-testid="demo-current-system"`), and the D4 note about not sending student lists.
- [x] Send `topic: 'Migration'` and `currentSystem` via the generated client (run `/codegen`).
- [x] Success text for flytning: "Tak! Vi skriver inden for 1–2 hverdage med, hvordan I sender os skemaet."

### 4. API — demo request

- [x] `Services/DemoRequestService.cs`: `SubmitAsync(DemoRequest, ct)` builds and sends the email (moved from the controller). Register in `AddDomainServices`.
- [x] Request record next to the service: existing fields plus `DemoRequestTopic Topic = Demo` (enum `Demo | Migration`) and `[MaxLength(200)] string? CurrentSystem`. Keep the existing JSON field names (`navn`, `skole`, ...) so the client doesn't break. Renaming them to English is a separate change.
- [x] Subject: `Demo-forespørgsel fra {skole}` / `Flyttehjælp: {skole} (fra {system})`. Body line `Nuværende system: ...` when set.
- [x] Controller: bind, call the service, `Ok()`. Rate limit unchanged.

### 5. In the app: where a trial school finds it

- [x] [ImportPage.tsx](../web/src/pages/ImportPage.tsx): one line at the top: "Kommer I fra et andet system? Vi sætter jeres skema op gratis. [Få hjælp]" → `/book-demo?emne=flytning`. `data-testid="import-migration-help-link"`.
- [x] [SchoolSetupWizardPage.tsx](../web/src/pages/SchoolSetupWizardPage.tsx): the same line on the first step.
- [ ] Founder welcome email ([task 52](completed/52-founder-welcome-email.md)): add one sentence if that task isn't done yet, otherwise a follow-up.

### 6. Runbook: `docs/MIGRATION_HELP.md`

The runbook is a must-have. Whoever does a migration follows it step by step, with no memory of the last one. This task writes the manual version. [Task 57](57-migration-cli.md) replaces steps 4–5 with `migrate plan` / `migrate apply`. Contents:

1. **Reply** within 1–2 working days, using a reply template in the runbook. Ask for the current schema and ringetider. Include the invite instructions (D3) with the exact e-mail `support+<slug>@skoleoverblikket.dk`.
2. **Check preconditions**: the school has accepted the DPA (signup does this), and the invite has arrived in the `support@` mailbox in Zoho. Only then do we work in their tenant.
3. **Receive files** into a local folder outside the repo, `~/skoleoverblikket-migrations/<slug>/`, on an encrypted disk. Never in the repo, never pasted into Claude/ChatGPT. The workstation is in the EU, and the folder is excluded from any sync or backup that isn't EU-based (OneDrive, iCloud, Google Drive, Dropbox and similar US services are out, unless set to EU data residency).
4. **Set up** in this order: ringetider → lokaler → fag → medarbejdere → klasser → schema. Use `/import` wherever it has a tab.
5. **Check**: the conflict panel on each class schema is empty, and the hours report matches the source roughly.
6. **Optional call**: book the 30-minute call for the students/parents paste import.
7. **Hand over**: delete the local folder and the received e-mails, then send the "tjek det" email (D6), using a template. Log hours and source system in the private hours sheet.
8. **After 14 days**: remind the school to remove the support staff member if it's still there.

The reply templates and the hand-over template live in the runbook, in Danish, ready to copy.

## Built (2026-12-22, branch `feat/56-free-migration-help`)

Started on top of PR #232, which added the [switching-from-existing-systems](../docs/adr/switching-from-existing-systems.md) ADR and the PRD edits; rebased onto `main` once it merged.

Choices made while building:

- **No separate ADR.** §1 asked for `docs/adr/free-migration-help.md`. The switching ADR (PR #232) already records the free-help decision, rejects the paid alternative and rewrites the PRD lines, so a second ADR would duplicate it. PRICING.md links to the switching ADR and the runbook.
- **The site doesn't use the generated client.** It's a static Astro page that posts with `fetch`, so `topic` and `currentSystem` go in that body. `/codegen` was still run so the OpenAPI spec matches.
- **The variant is chosen in the browser.** The site is static, so an inline script reads `?emne=flytning` while the page is parsed, shows one variant and disables the hidden "Hvilket system" field so it isn't sent.
- **Subject without a system**: `Flyttehjælp: {skole}` when the field is left empty.
- **Setup wizard**: the line sits on step 1 (Skoledag), as the spec says.
- **The help article** for Importer data mentions the **Få hjælp** link, and its keywords include "flyttehjælp" and "skifte system", so the search box finds it.
- **Runbook template A** asks the school to create the support user with **Opret medarbejder** and tick **Administratoradgang** after we accept, because that's the order the app allows.
- **E2E**: `migration-help.spec.ts` checks the Importer data link always. The landing → form → submit flow needs the Astro site, which the CI e2e stack doesn't run, so it skips there and runs locally against Aspire. It answers the POST in the browser and checks the body; `DemoRequestTests` covers the API.

Left:

- [ ] Founder welcome email: add one sentence ("Kommer I fra et andet system, sætter jeg gerne jeres skema op gratis. Svar bare på den her mail."). Not done here because Niels wrote that email in his own voice.
- [ ] Niels: make sure `support@skoleoverblikket.dk` exists in Zoho (precondition for D3).
- [ ] Niels: read the runbook's Danish templates before the first migration.
- [x] [Task 101](completed/101-switching-pages.md): the /skift-system page and the hero link.

## Testing

- **API** (new `DemoRequestTests.cs`, since the endpoint has no test today): POST with `topic: Migration` and `currentSystem` → 200, and the fake `IEmailSender` gets the subject `Flyttehjælp: ...` with the system in the body. POST without `topic` → old subject (backwards compatible).
- **Playwright** (`web/tests/e2e/migration-help.spec.ts`, one flow): landing page → `migration-cta` → form shows `demo-current-system` → submit → success text. Selectors: `data-testid` only.
- Manual: the landing section at 375 px, no horizontal scroll.

## Settled

- Plus addressing works in Zoho (D3).
- The support user showing up in staff lists is accepted (D3, D6).
- Free with no cap. Revisit when the hours log (runbook step 7) shows the cost. Scaling is [task 57](57-migration-cli.md).
- Competitors are named on the page (D7). SEO pages like "skift fra Skoleintra" are a separate follow-up under [task 40](completed/40-seo.md).
