---
title: 'Task index'
purpose: 'Single prioritized list of open tasks, so "implement next task" has one obvious answer.'
description: >-
  Every open task in tasks/, ranked by business value against cost. Quick wins
  and customer-promise fixes first, then data safety, then features that sell
  the product to friskoler, then AI and feedback automation, then the folkeskole
  (STIL/Aula) track. Update this file whenever a task is added or completed.
status: 'Active'
---

# Task index

## TL;DR

"Implement next task" = the first row in **Up next** whose dependencies are done and whose owner isn't *Niels only*. When a task ships: move its file to [completed/](completed/) and delete its row here. New task: give it a row in the right spot, don't append to the bottom by default.

**Size**: S ≈ under a day, M ≈ 1–3 days, L ≈ a week or more. **Owner**: *Agent* = an agent can do it end to end. *Niels + agent* = needs Niels for accounts, servers or decisions, an agent does the code. *Niels only* = no code to write.

## Do now (no code)

- **Dokploy backup retention → 14 days.** The DPA promises 14 days ([53](53-restore-drill.md) context), the ADR says 30. Five minutes in Dokploy. Don't wait for 53 or 54.
- **Lawyer review of the DPA**, see [TO_VERIFY.md](TO_VERIFY.md) "Your turn". Blocks relying on the DPA in sales.

## Up next

| # | Task | Size | Owner | Depends on | Why this spot |
|---|---|---|---|---|---|
| 1 | [61 School roles in the API](61-school-roles-in-api.md) | S | Niels | — | **Phase B built 2026-11-19** (branch `feat/61-phase-b`). Left: run the SQL check in the task file on prod before merging, deploy, then delete the realm roles in prod Keycloak. |
| 2 | [54 Postgres into compose on the current VPS](54-move-vps.md) | L | Niels + agent | 60 Phase 0 + A (code done 2026-10-07) | Prod Postgres is reachable (but secure) from the internet, and RPO is 24h. No VPS move: removing an unrelated Dokploy stack frees the RAM; a bigger VPS waits until we scale. Absorbs 53 phases 4–5. Ships together with 60 Phase A, or prod has no backups after the cutover. |
| 3 | [60 Backup agent and break-glass console](60-backup-console.md) | L | Niels | 54 (ships with the cutover) | Code for Phases 0–C is done and proven on a local stack. Left: OVH repo and ops buckets with keys, turning on the `selfhosted-db` profile at the 54 cutover, one real restore through the wizard. |
| 4 | [53 Restore drill and off-site backup](53-restore-drill.md) | M | Niels + agent | 54, 60 | Drill itself moved to 60. What's left: runbook, off-site copy of DB and files, quarterly full-rebuild drill. Losing a school's data would end the company. |
| 5 | [82 Prod Keycloak and the smoke school as config](82-rebuildable-prod-config.md) | M | Niels + agent | 54 | A new server or a restore without the Keycloak database needs SMTP, the admin client secret, the superadmin and smoke logins and the smoke school clicked together again. Scripts make it rebuildable; cheap now, with no real schools. |
| 6 | [44 Auto-rollback and deploy safety net](44-auto-rollback.md) | M | Niels | — | **Code built 2026-10-26; secrets, Pingpuffin and required checks done (2026-11-28).** Left: one rollback drill (no rollback has ever run). Prerequisite for the feedback chain (45–47). |
| 7 | [85 Preview a file by clicking its row, and fix jpg preview](85-file-row-preview.md) | S | Niels | — | **Built 2026-12-08** (#184, 571778a). Deployed as f5be345, then rolled back to d974e81 when the prod smoke login failed (cause still open, likely the smoke user, not this change): row click opens the preview, and file links are signed for the private bucket; e2e checks the image loads. Left: open a jpg on prod, then move the task to completed/. |
| 8 | [84 Skip Staging e2e and deploy when nothing that ships changed](84-skip-deploy-without-stack-changes.md) | S | Niels | — | **Built 2026-12-08**, branch `feat/84-skip-deploy-without-stack-changes`. Staging skips e2e and the deploy when no shipped path changed since prod's commit. Left: merge, then check on main that a docs-only merge skips and an api/web merge deploys. |
| 9 | [86 Bottom bar with Mere and search on phones](86-phone-bottom-bar.md) | M | Agent | — | **Phase 1 merged (#188); phase 2 built 2026-12-09** (branch `feat/86-phase-2-search`): record search and the elev page. Left: merge. On phones every page sits behind a hamburger drawer. Four role-specific tabs plus Mere (every other page, with search) put Mit skema, Vikardækning and Ugeplan one tap away. Phase 2 adds search over klasser, medarbejdere, lokaler and elever, and an elev contact page. Picks made 2026-12-07. |
| 10 | [87 Klasser page that works with many classes](87-classes-page-revamp.md) | M | Agent | Phase 0: none. Phase 1: Niels's pick; if the pick is List + detail, possibly 88 phase 1 | Past ~10 classes, or with names like "Bikuben" and "Mellemtrinnet", the flat accordion is slow to scan, worst on a phone. Hanne opens it daily. Prototypes first, then build the pick. |
| 11 | [88 Detail pages for klasse, medarbejder and lokale](88-record-detail-pages.md) | L | Agent | Phase 0: none (one artifact with 87). Phase 1: Niels's pick of actions and layout | Search finds a class, medarbejder or lokale but opens a list or a week grid. People search to do something (call a sick teacher, check a free lokale, see what a class has now), so each hit gets a page with I dag and its top actions. |
| 12 | [81 E2E coverage for critical flows](81-e2e-critical-flows.md) | M | Agent | — | **Built 2026-12-10** (branch `feat/81-e2e-critical-flows`): specs for the schema builder, ferieindmelding, SFO, stå-mål-med, årsrul and billing, and a wider prod smoke test. Left: merge after green PR e2e and Staging, then watch the first prod smoke run. Before 73, 74 and 79 refactor these pages. |
| 13 | [64 Account self-service and two-factor](64-account-self-service-mfa.md) | M | Niels + agent | — (D3, D5 decided 2026-10-31) | Nobody can change their own password today, and the superadmin login that reads every school has no second factor. Phase 1 (password, authenticator app, recovery codes, log out everywhere) first; passkeys and "require for admins" later. |
| 14 | [20 Stå mål med — Fase 3](20-staa-maal-med-fase3.md) | L | Agent | — | Status Ready. §1a publishing is a legal need for every friskole (primary market) and the copy promising it was pulled until it ships. Sells the board/governance module. |
| 15 | [37 Skole-hjem-samtaler sign-up](37-parent-teacher-signup.md) | M | Agent | — | Every school runs these twice a year, today on paper or email. Visible to every parent, strengthens the paid parent module. |
| 16 | [77 Measure AI crawler and assistant traffic](77-ai-traffic-measurement.md) | S | Niels + agent | — | Marketing traffic is served by nginx and may not reach Loki at all. Gives 75 and 76 a baseline, so we know whether agent work pays off. |
| 17 | [75 Agent-readable marketing site](75-agent-readable-site.md) | M | Agent | — (77 ideally first) | From the 2026-11-18 agent-ready.dev scan: every unknown path returns the SPA shell with 200, so llms.txt, Markdown mirrors and well-known paths all serve HTML. Adds llms.txt, Markdown negotiation, generated sitemaps, noindex on app routes, and forms browser agents can fill. Public pages only, no MCP. |
| 18 | [76 Content AI assistants can quote](76-agent-quotable-content.md) | M | Niels + agent | 75 Phase 2 | /priser, feature pages, FAQ and comparison pages that answer what schools ask ChatGPT when picking a system. Niels approves copy and competitor facts. |
| 19 | [78 Promo videos on the landing page](78-landing-promo-videos.md) | S | Agent | — (Niels approves copy for two new blocks) | Four promo clips are recorded and unused. Motion shows drag-and-drop conflicts, vikardækning and the parent phone view better than screenshots. Pairs with 75/76 marketing work. |
| 20 | [25 Schema import via AI](25-schema-import.md) | M | Niels + agent | Model eval | Re-typing the old schema is the biggest switching barrier for a new school. Builds the shared Scaleway LLM client that 46 and 21 reuse (unless 46 lands first). |
| 21 | [66 AI suggestions in the ugeplan](66-ai-weekplan-suggestions.md) | M | Agent | Model eval | Every teacher fills the ugeplan every week; one click drafts the next lesson and lektier from the class's last ~12 lessons. Daily value, unlike 25 (onboarding) and 21 (once a year). Builds the shared LLM client if it lands before 25/46. |
| 22 | [45 Feedback button](feedback/45-feedback-capture.md) | M | Agent | 44, Kupro 047 | Two-click bug reports with context, built on Kupro's feedback widget (Kupro task 047). More valuable once there are more schools than Niels can talk to directly. |
| 23 | [41 Uncovered lesson tracking](41-uncovered-lesson-tracking.md) | S | Agent | — (task 38 shipped) | Small read-only count next to the Stå mål med coverage view. Pairs naturally with 20 Fase 3. |
| 24 | [67 Shared UI components, round 1](67-shared-ui-components-round-1.md) | L | Agent | — (picks made 2026-10-31) | **All five parts built, PR #89.** Builds Niels's round 1 picks as shared components and moves pages onto them: person list and data table with search/filter/sort, the select family, the parent ugeplan with today preselected and "Generelt for ugen" on top, the lesson editor with autosave and "Næste lektion", and a one-list file picker with upload status. Five parts, one PR. Teachers and parents use these screens every day. |
| 25 | [73 Shared UI components, round 2](73-shared-ui-components-round-2.md) | L | Agent | 67 (PR #89 merged) | Builds Niels's round 2 picks (2026-11-02): one dialog, delete in tiers, save messages, states, buttons, fields, badges, tabs, week list with holidays, page header. Also stops one-click deletion of a subject that removes its lessons in every class. Trash for files needs Niels's migration label. |
| 26 | [74 Back navigation that restores the page](74-back-navigation-restores-state.md) | L | Agent | PR #89; one PR, part 5 waits for 73 part 2 and Niels's Q4 | Going back resets the week, tab, folder, open accordions and scroll, and scroll doesn't even reset on a new page. One rule (back is browser back, with the parent route as fallback), page state in the URL or the history entry, then every page moved over. Every user hits it many times a day, most on phones. |
| 27 | [79 Architecture deepening, round 1](79-architecture-deepening-round-1.md) | L | Agent | Phase 6 with Phase 1 or 2; Niels decides school-year start (Phase 2) | Phase 0 is a quick fix: the file browser calls both `/files` and `/board-files`, so board members likely get a 403 on every view. The rest moves rules out of the most-changed controllers and pages (ugeplan, holidays and "today", files, SFO, parent links) so new features stop breaking them. Also fixes the UTC vs Danish "today" mismatch around midnight. |
| 28 | [50 Parent dashboard](50-parent-dashboard.md) | M | Agent | Grill first (43 done) | Stub with open questions. Reuses the Links card from 43. |
| 29 | [46 Feedback AI triage](feedback/46-feedback-ai-triage.md) | M | Niels + agent | 45, model eval | Only pays off once 45 produces real report volume. |
| 30 | [47 Feedback AI fix PRs](feedback/47-feedback-ai-fix-prs.md) | M | Agent | 44, 46 | Last link in the feedback chain. Auto-merge ships disabled. |
| 31 | [21 AI schema suggestions](21-ai-suggestions-for-schema.md) | M | Agent | Shared LLM client (25 or 46) | Nice to have. Hanne builds a schema once a year, and 25 covers the switching case. |
| 32 | [59 Microsoft and Google login](59-microsoft-google-login.md) | M | Niels + agent | Ask schools which accounts staff use | Free replacement for UNI•Login (07, parked over STIL fees). One password fewer for staff. Niels checks with schools first. |
| 33 | [62 Move billing from Stripe to Alunta](62-stripe-to-alunta.md) | L | Niels + agent | Niels decides D1, D3, D4 (D2 settled), ADR superseding stripe-checkout-billing | Feasible and EU-hosted (investigated 2026-10-26, Alunta answers 2026-10-27). Adds invoice, EAN, Betalingsservice and MobilePay payment. Move up if a school asks to pay by invoice or EAN. |
| 34 | [80 Local load testing for a large school](80-local-load-testing.md) | M | Agent | 72 or a separate worktree | Nobody knows how an ~800-student school performs, and the conflict check loads every slot in the school on each edit. Move up before a school over ~500 students signs up. |
| 35 | [72 One dev Postgres per worktree](72-dev-postgres-per-worktree.md) | S | Agent | None | Aspire stacks in different worktrees run separate Postgres servers on the same data volume, which can corrupt dev data. Dev only, but every parallel agent session risks it. |

## Held-back dependency upgrades

Dependabot PRs too risky to merge as-is. Do them when there's time to watch the result; none blocks a feature. Stripe.net majors are deliberately skipped (see [71](completed/71-nuget-updates.md)).

| # | Task | Size | Owner | Replaces | Why held back |
|---|---|---|---|---|---|
| 1 | [68 TypeScript 7](68-typescript-6-and-7.md) | S | Agent | #78 | TS 6 shipped (#97). TS 7 is blocked until openapi-ts stops using the JS compiler API. |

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

## Needs a spec before it can be ranked

| File | Note |
|---|---|
| [33-app.md](33-app.md) | Empty. |

## Not tasks

- [TO_VERIFY.md](TO_VERIFY.md): manual UI acceptance checklist.
