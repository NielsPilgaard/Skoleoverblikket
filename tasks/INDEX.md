---
title: 'Task index'
purpose: 'Single prioritized list of open tasks, so "implement next task" has one obvious answer.'
description: >-
  Every open task in tasks/, ranked by business value against cost. Quick wins
  and customer-promise fixes first, then switching from existing systems, then data safety, then features that sell
  the product to friskoler, then AI and feedback automation, then the folkeskole
  (STIL/Aula) track. Update this file whenever a task is added or completed.
status: 'Active'
---

# Task index

## TL;DR

"Implement next task" = the first row in **Up next** whose dependencies are done and whose owner isn't *Niels only*. When a task ships: move its file to [completed/](completed/) and delete its row here. New task: give it a row in the right spot, don't append to the bottom by default.

**Size**: S ≈ under a day, M ≈ 1–3 days, L ≈ a week or more. **Owner**: *Agent* = an agent can do it end to end. *Niels + agent* = needs Niels for accounts, servers or decisions, an agent does the code. *Niels only* = no code to write.

## Up next

| # | Task | Size | Owner | Depends on | Why this spot |
|---|---|---|---|---|---|
| 1 | [25 Schema import via AI](25-schema-import.md) | M | Niels + agent | Production key | **Built 2026-12-13** (branch `feat/25-schema-import`), with the shared LLM client that 46, 66 and 21 reuse. Left (Niels): `Llm_ApiKey` in Dokploy before merging, the migration label, and a try with 2–4 more real schedules. The first one works, also as a scan. |
| 2 | [66 AI suggestions in the ugeplan](66-ai-weekplan-suggestions.md) | M | Niels + agent | Migration label | **Built 2026-12-15** (branch `feat/66-ai-weekplan-suggestions`): "Foreslå indhold" drafts the next lesson and lektier from the class's last ~12 lessons, names removed, 30 a day per person. Eval picked `deepseek-v4.1-flash-1017`. Left (Niels): the `migration-reviewed` label, merge, a try on a real class once the production key is set. |
| 3 | [91 Fresh promo media from the seed-demo schools](91-fresh-promo-media.md) | M | Niels + agent | — | **Built 2026-12-20** (branch `feat/91-fresh-promo-media`), 78 included: eight clips that tell one story and new screenshots from the seed-demo Lærkely Friskole, shown on the landing page. Left (Niels): check Safari on a Mac and an iPhone. |
| 4 | [56 Gratis flyttehjælp](56-free-migration-help.md) | M | Niels + agent | — | **Built 2026-12-22** (branch `feat/56-free-migration-help`): landing section, `/book-demo?emne=flytning`, links from Importer data and the setup wizard, `DemoRequestService`, runbook [MIGRATION_HELP.md](../docs/MIGRATION_HELP.md). Left (Niels): `support@` in Zoho, read the runbook templates, merge after #232. |
| 5 | [107 Partner invites and commission](107-partner-invites.md) | M | Niels + agent | Migration label | **Built 2026-12-26** (branch `feat/107-partner-invites`, on top of 89): invite link and QR code with a longer trial, partner login with Mine skoler, commission from Stripe invoices, and partners in the backoffice. Left (Niels): the `migration-reviewed` label, `charge.refunded` on the production Stripe webhook, merge after 89. |
| 6 | [100 Hele skolens skema fra skemaprogrammer](100-whole-school-schedule-import.md) | L | Niels + agent | Phase 1: migration label. Phase 2: 94, and an export from a school | **Switching focus. Phase 1 (Untis) built 2026-12-29** (branch `feat/100-whole-school-schedule-import`): the whole school's skema from Untis, with a preview, and again when it changes. Left (Niels): merge, a try with a Danish school's Untis export, and whether schools can send us a file from the app. Next: phase 2, any format a school sends. |
| 7 | [106 Projektundervisning](106-project-lessons.md) | M | Agent | Migration label | **Switching focus. Part 1 merged (#270), part 2 built 2026-12-31** (branch `feat/106-shared-hours`): several people per lektion, and a fag can count towards several categories in Stå mål med. Left (Niels): the `migration-reviewed` label and merge. |
| 8 | [94 Hold på tværs af klasser](94-hold-across-classes.md) | M | Agent | Migration label | **Switching focus.** Shared lektioner show as teacher conflicts today, and real schemas are full of them. Linked lektioner, decided 2026-12-29. Særlig uge (emneuger) is a second phase. |
| 9 | [114 Læg jeres filer her, og skift](114-drop-your-files-and-switch.md) | L | Agent (phase 1–3), Niels (phase 0) | 25's production key. Better after 94 | **Switching focus.** Schools should be able to switch on their own. Phase 1: one Excel, CSV or PDF file with skemaer for all klasser, in the preview the Untis import already has. Phase 0, watching two secretaries try today's import, decides whether phases 2 and 3 are worth it. |
| 10 | [103 Skolepenge og SFO-betaling til regnskabsprogrammet](103-skolepenge-export.md) | M–L | Agent (phase 0, 1), Niels + agent (phase 2) | Phase 0: none | First outgoing connection ([ADR](../docs/adr/build-or-integrate.md)). Removes Hanne's monthly double entry into the accounting system, and a school keeps its bookkeeping when it switches. Phase 0 checks what e-conomic, Uniconta and Dinero can import before we promise it. |
| 11 | [93 Aflyste og ændrede lektioner](93-cancelled-and-changed-lessons.md) | M | Agent | Migration label | Parents and teachers see it every week. Makes 41's count exact, and 96 and 99 build on it. |
| 12 | [104 Klasser med flere klassetrin](104-mixed-grade-classes.md) | S–M | Agent | Migration label | Coverage checks each trin of a 2.–3. klasse. Small, and sells to small friskoler. |
| 13 | [89 Databehandleraftale v1.3 and short terms of service](89-dpa-v1-2.md) | M | Niels + agent | Migration label | **Built 2026-12-25** (branch `feat/89-dpa-v1-3`): version 1.3 with annexes, handelsbetingelser, legal name and CVR with the acceptance, a cleaned-up sub-processor list, scrubbed logs and traces, and deletion of trials nobody bought. Left (Niels): the steps before deploy in the task, then merge. Must land before relying on the DPA in sales. |
| 14 | [53 Restore drill and off-site backup](53-restore-drill.md) | M | Niels + agent | — (54, 60 done) | Drill itself moved to 60. Off-site copy runs (Scaleway repo2 + encrypted files copy) and is in DPA 1.2; left: the open Phase 2 checkboxes and the quarterly full-rebuild drill. Losing a school's data would end the company. |
| 15 | [110 Beskeder, klassechat and kontaktbog get owning services](110-conversation-services.md) | M–L | Agent | — | Phase 0 (S) earns the spot: group messages seem to be emailed twice, and one ignores the recipient's settings. Phases 1 and 2 can wait until their code next changes. |
| 16 | [82 Prod Keycloak and the smoke school as config](82-rebuildable-prod-config.md) | M | Niels + agent | — (54 done) | **Built 2026-12-16** (branch `feat/82-rebuildable-prod-config`): sync-keycloak-auth.ps1 also sets SMTP, the admin client secret and the superadmin; seed-smoke-school.ps1 creates the smoke school through the API. Proven on the local fake prod. Left (Niels): merge, then one dry run and `-Apply` of each against prod. |
| 17 | [90 Assistant: type what you want to do](90-in-app-assistant.md) | L | Niels + agent | Layout picked 2026-12-14. Phase 3: 25 merged | **Phase 1 built 2026-12-18** (branch `claude/kind-pascal-hsyw2r`): search box at the top of the laptop sidebar, page synonyms. **Phase 2 built 2026-12-22** (branch `feat/90-help-articles`): 30 help articles found from the search box. Niels reads the articles. Next: Phase 3, commands. Hanne types "meld Frank syg" and the right form opens, filled in. She presses the button herself, unless she turns on full auto, which has undo and a log. It also answers "hvem har 1.a nu?" and "hvordan tilføjer jeg en lærer?". Phase 1 alone gives laptops the search only phones have today. Reuses 25's LLM client and Kupro's voice-command pattern. |
| 18 | [87 Klasser page that works with many classes](87-classes-page-revamp.md) | M | Agent | Phase 0: none. Phase 1: Niels's pick; if the pick is List + detail, possibly 88 phase 1 | Past ~10 classes, or with names like "Bikuben" and "Mellemtrinnet", the flat accordion is slow to scan, worst on a phone. Hanne opens it daily. Prototypes first, then build the pick. |
| 19 | [88 Detail pages for klasse, medarbejder and lokale](88-record-detail-pages.md) | L | Agent | Phase 0: none (one artifact with 87). Phase 1: Niels's pick of actions and layout | Search finds a class, medarbejder or lokale but opens a list or a week grid. People search to do something (call a sick teacher, check a free lokale, see what a class has now), so each hit gets a page with I dag and its top actions. |
| 20 | [81 E2E coverage for critical flows](81-e2e-critical-flows.md) | M | Agent | — | **Built 2026-12-10** (branch `feat/81-e2e-critical-flows`): specs for the schema builder, ferieindmelding, SFO, stå-mål-med, årsrul and billing, and a wider prod smoke test. PR #193 green (e2e included). Left: merge, green Staging, then watch the first prod smoke run. Before 73, 74 and 79 refactor these pages. |
| 21 | [64 Account self-service and two-factor](64-account-self-service-mfa.md) | M | Niels + agent | — (D3, D5 decided 2026-10-31) | Nobody can change their own password today, and the superadmin login that reads every school has no second factor. Phase 1 (password, authenticator app, recovery codes, log out everywhere) first; passkeys and "require for admins" later. |
| 22 | [20 Stå mål med — Fase 3](20-staa-maal-med-fase3.md) | L | Agent | — | Status Ready. §1a publishing is a legal need for every friskole (primary market) and the copy promising it was pulled until it ships. Sells the board/governance module. |
| 23 | [37 Skole-hjem-samtaler sign-up](37-parent-teacher-signup.md) | M | Agent | — | Every school runs these twice a year, today on paper or email. Visible to every parent, strengthens the paid parent module. |
| 24 | [105 Lektionstider der varierer per dag](105-time-slots-per-weekday.md) | M–L | Agent | Migration label | Short fredag, long onsdag. Most work is the schema builder grid. |
| 25 | [95 Fagfordeling](95-fagfordeling.md) | L | Agent | Migration label | Saves the leader the most time once a year, in spring. |
| 26 | [96 Booking af lokaler og ressourcer](96-room-and-resource-booking.md) | M | Agent | Migration label (93 ideally first) | Replaces asking in the staff room. Uses room changes from 93. |
| 27 | [99 Personligt kalenderabonnement](99-personal-calendar-feed.md) | M | Agent | Migration label (93 ideally first) | Lektioner on the teacher's phone, ferie and events in the family calendar. Anonymous token endpoint: security review needed. |
| 28 | [92 Staff create folders, rename and delete their own](92-staff-file-folders.md) | S–M | Agent | Migration label | Teachers must ask the office for every folder under Filer today. Niels decided 2026-12-22: staff create, and rename or delete their own. |
| 29 | [77 Measure AI crawler and assistant traffic](77-ai-traffic-measurement.md) | S | Niels + agent | — | Marketing traffic is served by nginx and may not reach Loki at all. Gives 75 and 76 a baseline, so we know whether agent work pays off. |
| 30 | [75 Agent-readable marketing site](75-agent-readable-site.md) | M | Agent | — (77 ideally first) | **Built 2026-12-18** (branch `feat/seo-fixes`): Astro site on the apex with Markdown negotiation, llms.txt and sitemaps; app moved to app.skoleoverblikket.dk. Left (Niels): DNS for app., the prod Keycloak redirect update, merge and deploy, then the Phase 4 scans. |
| 31 | [76 Content AI assistants can quote](76-agent-quotable-content.md) | M | Niels + agent | 75 Phase 2 | /priser, feature pages, FAQ, comparison pages and public help pages (from 90's articles) that answer what schools ask ChatGPT when picking a system. Niels approves copy and competitor facts. |
| 32 | [45 Feedback button](feedback/45-feedback-capture.md) | M | Agent | Kupro 047 (44 done) | Two-click bug reports with context, built on Kupro's feedback widget (Kupro task 047). More valuable once there are more schools than Niels can talk to directly. |
| 33 | [41 Uncovered lesson tracking](41-uncovered-lesson-tracking.md) | S | Agent | — (task 38 shipped) | Small read-only count next to the Stå mål med coverage view. Pairs naturally with 20 Fase 3. |
| 34 | [67 Shared UI components, round 1](67-shared-ui-components-round-1.md) | L | Agent | — (picks made 2026-10-31) | **All five parts built, PR #89.** Builds Niels's round 1 picks as shared components and moves pages onto them: person list and data table with search/filter/sort, the select family, the parent ugeplan with today preselected and "Generelt for ugen" on top, the lesson editor with autosave and "Næste lektion", and a one-list file picker with upload status. Five parts, one PR. Teachers and parents use these screens every day. |
| 35 | [73 Shared UI components, round 2](73-shared-ui-components-round-2.md) | L | Agent | 67 (PR #89 merged) | Builds Niels's round 2 picks (2026-11-02): one dialog, delete in tiers, save messages, states, buttons, fields, badges, tabs, week list with holidays, page header. Also stops one-click deletion of a subject that removes its lessons in every class. Trash for files needs Niels's migration label. |
| 36 | [74 Back navigation that restores the page](74-back-navigation-restores-state.md) | L | Agent | PR #89; one PR, part 5 waits for 73 part 2 | Going back resets the week, tab, folder, open accordions and scroll, and scroll doesn't even reset on a new page. One rule (back is browser back, with the parent route as fallback), page state in the URL or the history entry, then every page moved over. Every user hits it many times a day, most on phones. |
| 37 | [79 Architecture deepening, round 1](79-architecture-deepening-round-1.md) | L | Agent | Phase 6 with Phase 1 or 2 | Phase 0 is a quick fix: the file browser calls both `/files` and `/board-files`, so board members likely get a 403 on every view. The rest moves rules out of the most-changed controllers and pages (ugeplan, holidays and "today", files, SFO, parent links) so new features stop breaking them. Also fixes the UTC vs Danish "today" mismatch around midnight. |
| 38 | [112 One upload path, klassechat included](112-one-upload-path-with-chat.md) | S | Agent | With 79 phase 3 | Three versions of the upload rules, with three quota sums. Cheapest in the same PR as 79 phase 3. |
| 39 | [50 Parent dashboard](50-parent-dashboard.md) | M | Agent | — (43 done) | Decided 2026-12-29: all children on one page, today inline, unread counts. Parents open it daily. |
| 40 | [33 App på telefonen](33-installable-web-app.md) | S + M | Agent | Phase 1: none. Phase 2: migration label, production push keys | Installable web app, no app stores (decided 2026-12-29). Phase 1 puts it on the home screen, phase 2 adds push. |
| 41 | [46 Feedback AI triage](feedback/46-feedback-ai-triage.md) | M | Niels + agent | 45, model eval | Only pays off once 45 produces real report volume. |
| 42 | [47 Feedback AI fix PRs](feedback/47-feedback-ai-fix-prs.md) | M | Agent | 46 (44 done) | Last link in the feedback chain. Auto-merge ships disabled. |
| 43 | [21 AI schema suggestions](21-ai-suggestions-for-schema.md) | M | Agent | 25 (shared LLM client) | Nice to have. Hanne builds a schema once a year, and 25 covers the switching case. |
| 44 | [80 Local load testing for a large school](80-local-load-testing.md) | M | Agent | None (Phase 1, the generator, is done) | Nobody knows how an ~800-student school performs, and the conflict check loads every slot in the school on each edit. Move up before a school over ~500 students signs up. |
| 45 | [72 One dev Postgres per worktree](72-dev-postgres-per-worktree.md) | S | Agent | None | Aspire stacks in different worktrees run separate Postgres servers on the same data volume, which can corrupt dev data. Dev only, but every parallel agent session risks it. |

## To rank in planning

Not ranked yet: place each in **Up next** or **Later** during planning. The Lectio comparison tasks were decided and ranked on 2026-12-29.

| Task | Size | Owner | Note |
|---|---|---|---|
| [113 Keep the agreement acceptance after a school is deleted](113-archive-agreement-acceptances.md) | S | Agent | Section 10 of the databehandleraftale promises it. Kept for 3 years. Needs a migration. Build before the first school can be deleted. |
| [104 More schools per VPS](104-more-schools-per-vps.md) | M | Agent (Niels runs the prod load test) | Status Ready, but had no row here. Caches the dashboards. Needed when about 10 large schools peak at once. |

## Held-back dependency upgrades

Dependabot PRs too risky to merge as-is. Do them when there's time to watch the result; none blocks a feature. Stripe.net majors are deliberately skipped (see [71](completed/71-nuget-updates.md)).

| # | Task | Size | Owner | Replaces | Why held back |
|---|---|---|---|---|---|
| 46 | [68 TypeScript 7](68-typescript-6-and-7.md) | S | Agent | #78 | TS 6 shipped (#97). TS 7 is blocked until openapi-ts stops using the JS compiler API. |

## Folkeskole track (blocked on STIL / Aula)

Secondary market. Runs in parallel with the list above because the calendar time is bureaucracy, not code.

| Task | Size | Owner | Blocked on |
|---|---|---|---|
| [07 UNI•Login SSO](07-uni-login.md) | L | Niels + agent | **Parked 2026-10-07.** STIL charges 7,500 kr. setup + 7,500 kr./year. Don't order a tjeneste until a paying folkeskole asks or there are ~10+ paying schools. Use 59 meanwhile. |
| [23 STIL user data import](23-stil-userdata-import.md) | L | Niels + agent | 07 (parked), client certificate, a data agreement per school |
| [22 Aula widget](22-info-screen-module-aula-widget.md) | M | Niels + agent | Aula supplier access |

## Later

| Task | Why later |
|---|---|
| [20 Student module](20-student-module.md) | Large, and students aren't the buyer. Revisit when a school asks for it. |
| [57 Migration CLI](57-migration-cli.md) | Deferred 2027-01-02. Phase 1 (Excel template → plan → apply) is built. Left for when a school that doesn't use Untis asks us to move it: the login client in production, the first real migration, and phase 2, where an EU LLM drafts the file. Schools switching on their own comes first. |
| [62 Move billing from Stripe to Alunta](62-stripe-to-alunta.md) | Deferred 2026-12-10. Needs D1, D3, D4. Revisit if a school asks to pay by invoice or EAN. |
| [59 Microsoft and Google login](59-microsoft-google-login.md) | Deferred 2026-12-10. Schools not asked yet which accounts staff use. |
| [98 Prøveplanlægning](98-exam-planning.md) | Deferred 2026-12-29. Only schools with 8.–10. klasse. Full version when one asks, after 93 and 96. |

## Not tasks

- [TO_VERIFY.md](TO_VERIFY.md): manual UI acceptance checklist.
