---
title: 'Bottom bar with Mere and search on phones'
purpose: 'Replace the hamburger drawer on phones with a bottom tab bar per role, a Mere sheet with every other page, and search.'
description: >-
  Below lg the app shows a hamburger that opens the sidebar as a drawer, so every page is two taps away and the
  most used ones are hidden. Replace it with a bottom bar of four role-specific tabs plus Mere, a sheet with the rest
  of the sidebar, recently visited pages and a search field. Phase 1 searches pages only; phase 2 adds klasser, medarbejdere, lokaler and
  elever through a new role-scoped search endpoint, and an elev contact page. Modelled on Kupro task 042.
status: 'Done'
---

# Bottom bar with Mere and search on phones

## TL;DR

- **Why**: below `lg` (1024 px), [Layout.tsx](../../web/src/components/Layout.tsx) shows a top bar with a hamburger that slides in the whole sidebar. Thomas checking Mit skema or Hanne opening Vikardækning at 7:00 needs two taps and has to scan up to 20 items. Staff schedule views must work fully on a phone (AGENTS.md).
- **Pick (2026-12-07, Niels)**: a bottom bar with four tabs per role plus **Mere**. Mere is a sheet with every other sidebar page and a search field at the bottom. The slim top bar stays (logo, school name, bell); the hamburger and drawer go. Desktop (`lg` and up) is unchanged.
- **Reference**: Kupro built the same in its task 042 (`Kupro/web/src/app/TabBar.tsx`, `nav.ts`). Reuse the structure (one nav list read by both sidebar and bar, sheet above the bar, search by the thumb), not the code: Kupro uses TanStack Router, i18n and lucide; we use react-router, Danish strings and inline SVGs.
- **Two phases, two PRs**: phase 1 is the bar, Mere and search over pages (web only). Phase 2 adds search over klasser, medarbejdere, lokaler and elever (new API endpoint) and an elev contact page at `/elever/:id`.
- Size M (phase 1 S–M, phase 2 S–M). Owner: Agent.
- **Phase 1 built 2026-12-08** (branch `feat/86-phone-bottom-bar`). Nav list in `web/src/components/nav/`, e2e in `bottom-bar.mobile.spec.ts`. Tabs close Mere on click and the back button closes it, rather than closing on every pathname change: a tap on Mere while a lazy page loads would otherwise close it when the page arrives. Not done: `viewport-fit=cover` in `index.html`, so `env(safe-area-inset-bottom)` is 0 for now; adding it lets landscape iPhones draw pages under the notch, so it needs its own look. Phase 1 merged (#188).
- **Phase 2 built 2026-12-09** (branch `feat/86-phase-2-search`). `SearchService` + `GET /api/v1/search`, `StudentService.GetStudentAsync` + `GET /api/v1/students/{id}`, the class-scope rule moved to `ClassPermissionService.GetEditableClassIdsAsync`, `StudentPage` at `/elever/:studentId`, tests in `RecordSearchTests.cs` and `bottom-bar.mobile.spec.ts`. Choices: a hit returns `schemaId` (classes only) instead of a generic `target`, so the web keeps its Danish URLs, but a class hit now opens its panel on Klasser (`/klasser?classId=`) and task 88 replaces that with a class page; the elev card's class link opens the schema running today, else the latest; staff see parents on the card whether or not they set `ShareContactInfo` (that consent is for the parent directory); the Beskeder and Kontaktbog buttons open those pages, without preselecting the elev. Left: merge, then move this file to completed/.

## Tabs per role

| Role | Tab 1 | Tab 2 | Tab 3 | Tab 4 | 5 |
|---|---|---|---|---|---|
| Admin | Oversigt `/dashboard` | Vikardækning `/vikardaekning` | Kalender `/kalender` | Beskeder `/beskeder`, or Klasser `/klasser` without the parent module | Mere |
| Staff | Oversigt `/mig/oversigt` | Mit skema `/mig/skema` | Mit fravær `/mig/fravaer` | Kalender `/kalender` | Mere |
| Parent | Ugeplan | Kalender | Beskeder, or Fravær without the parent module | Kontakter `/foraeldrevisning/kontakt` | Mere |
| Board | Oversigt | Filer | Stå mål med | Links, or nothing when hidden | Mere |

- A tab is active on its own path and on its subpaths (`/vikardaekning/:id` lights Vikardækning). Any other page lights Mere.
- Parents get Skema, Fravær, Kontaktbog, Klassechat, Ferietilmelding and Links in Mere. Notifications stay on the bell in the top bar, not a tab.
- Tabs obey the same filters as the sidebar (role, `adminOnly`, `module`, `hideWhenNoLinks`). A tab whose page is filtered out falls back as listed; never show a tab the sidebar would hide.

## Phase 1: the bar, Mere and page search

1. **One nav list.** Move `navItemDefinitions`, `NavItem`, `SidebarRoute`, the visibility filter and `buildNavBlocks` out of [Sidebar.tsx](../../web/src/components/Sidebar.tsx) into `web/src/components/nav/navItems.tsx` with a `useNavItems()` hook. The sidebar footer links (Opsætningsguide, Abonnement, Indstillinger, Notifikationsindstillinger, Min profil, Min konto) join the same list with a `footer` flag, so Mere can show them too. `SidebarRoute` and [features.tsx](../../web/src/content/features.tsx)'s `sidebarRouteFeatures` keep working unchanged. Add a `mobileTab?: { roles: ...; slot: 1..4 }` (or a separate per-role tab table next to the list, whichever reads simpler) for the table above.
2. **`BottomBar.tsx`**: `fixed inset-x-0 bottom-0`, `lg:hidden`, `grid-cols-5`, `pb-[env(safe-area-inset-bottom)]`, white with a top border. Each tab is an icon (the nav item's SVG at 22 px) above a short label; at least 44 px tall. Active tab: brand colour, `aria-current="page"`. Labels that are too long get a `shortLabel` (`Vikar`, `Fravær`).
3. **Mere sheet**: a labelled dialog above the bar (the bar stays visible; tapping Mere again closes it, as do Escape, the backdrop and any link). Contents: every visible item not already a tab, grouped under the sidebar's group headings (no collapsing), then the footer items, RoleSwitcher, and Log ud. Max height about 85 dvh, scrolls inside. On close, focus returns to the Mere button. The sheet closes on navigation.
4. **Search** at the bottom of the sheet, by the thumb, not focused on open (the keyboard would cover the list). Typing filters the list to items whose label contains the text, case- and accent-insensitive (`æ`, `ø`, `å` match themselves; `aa` matches `å` is a nice-to-have). Enter opens the first hit. Empty state: "Ingen sider matcher".
   - **Senest besøgt**: at the top of Mere, chips for up to three places visited most recently, excluding the current page and the four tabs. Only pages from the nav list are recorded, never record pages (an elev page would put a child's name in browser storage). Keep them in `localStorage` under a key that includes the user's Keycloak subject and the school, so a shared phone or a role switch doesn't mix them. Clear them on Log ud. Drop entries the user can no longer see (role or module changed).
5. **Layout**: remove the hamburger and the drawer behaviour (`open`/`onClose`, the overlay, the `-translate-x-full` classes) from Sidebar; the `<aside>` becomes `hidden lg:flex`. Keep the mobile top bar with logo and `NotificationBell`. Give `<main>` bottom padding equal to the bar's height plus the safe area below `lg`.
6. **Collisions**: check every `fixed`/`sticky bottom-*` element below `lg` and lift it above the bar: [CookieBanner](../../web/src/components/CookieBanner.tsx), [OutageNotice](../../web/src/components/OutageNotice.tsx), [ViewModeToolbar](../../web/src/components/ViewModeToolbar.tsx), [CoursesSidebar](../../web/src/components/CoursesSidebar.tsx), [AttendancePage](../../web/src/pages/AttendancePage.tsx), and any toast or modal footer. Use a Tailwind theme variable `--spacing-bottombar` (0 at `lg`) so they all read one value.
7. **No sideways scroll** at 360 px on every tab page and the Mere sheet. Pages that are wider than the phone widen the fixed bar with them (Kupro hit this on two pages).
8. **E2E**: add a Playwright `mobile` project (360×780, `isMobile`) running only `*.mobile.spec.ts`. One `bottom-bar.mobile.spec.ts`: as admin, staff and parent, the four tabs are there and lead to their page; Mere lists the rest; searching "ferie" shows Ferietilmelding and Enter opens it; Escape closes Mere and focus returns. `data-testid`s: `bottom-bar`, `bottom-bar-tab-<route>`, `bottom-bar-more`, `more-sheet`, `more-search`, and the existing `nav-link-*` ids on items in the sheet. Any existing test that opens the drawer ("Åbn menu") moves to the bar.
9. **Landing page**: no new card. Update the feature card copy if one promises the phone views.

## Phase 2: search klasser, medarbejdere, lokaler and elever

The search field in Mere also finds records by name, below the page hits, from two letters, debounced ~150 ms.

- **API**: `GET /api/v1/search?q=` in a new `SearchController` + `SearchService` (read-only projections across the owning features' tables, which AGENTS.md allows). Returns up to ~8 hits: `{ kind, id, label, sublabel, target }`, where `target` is what the web needs to build the link (for example a class's active schema id). Tenant query filter applies; no `IgnoreQueryFilters`. Integration test per role, plus a tenant-isolation test (school A's search never returns school B's records).
- **Who finds what** (authorize with roles on the controller, scope by role in the service):

  | Role | Finds | Opens |
  |---|---|---|
  | Admin | Klasser, medarbejdere, lokaler, elever | Class's active schema (`/klasser/:id/skema/:schemaId`), `/medarbejdere/:id/skema`, `/lokaler/:id/skema`, `/elever/:id` |
  | Staff | Klasser, lokaler, elever in their own classes | Class schema read-only view, `/lokaler/:id/skema`, `/elever/:id` |
  | Parent, board | Nothing extra: pages only | |

- Staff don't find medarbejdere (OQ-1).
- **A teacher's own classes** (OQ-4): the rule fravær already uses, `AbsenceService.GetEditableClassIdsAsync`, the same as `EditClassRequirement`. Classes without `ClassPermission` rows are open to every staff member; classes with rows need the teacher's row. Move it to a shared place both services call (for example `ClassPermissionService`), don't copy it. In a school with no rows, every teacher finds every elev, the same as for fravær today.
- **Elev page** `/elever/:id` (admins, and staff for elever in their own classes), a contact card for the moments Hanne or a teacher needs to call home:
  - Name, avatar, class (link to its schema), SFO yes/no.
  - Each parent: name, phone as a `tel:` link, email as a `mailto:` link, and address. For `AdresseBeskyttet` parents nobody, admins included, sees phone, email or address (Niels, 2026-12-09: "we must respect address protection, no one can see it"): the service returns them as `null` and the page says the details are protected instead of showing empty fields.
  - A link to write in Kontaktbog or Beskeder to the parents, when the parent module is on.
  - Data comes from a new `GetStudentAsync(id)` on the service that owns students (create it if `StudentsController` still writes to `AppDbContext`; see AGENTS.md on legacy controllers), exposed as `GET /api/v1/students/{id}` with `[Authorize(Roles = "admin,staff")]`; the service checks the teacher's class scope and returns not found (404) for an elev outside it. The `/elever/:id` route needs a guard that admits staff, not `AdminRoute`; `/elever` itself stays admin-only. Integration tests: admin gets any elev; staff get an elev in an open class and in a class they have a row for, and 404 for a class with rows that aren't theirs; an `AdresseBeskyttet` parent comes back without phone, email and address for both admin and staff; parents and board get 403; another school's id gives 404.
  - Rows on [/elever](../../web/src/pages/StudentsPage.tsx) link to the same page, so it isn't only reachable through search.
  - Map `/elever/:id` in the landing page features if `tsc` asks; it's not a sidebar route.
  - Phone-first layout: it's opened from the bar's search, so it must work at 360 px.
- Match on name, initials (medarbejdere), and class name (`7a`, `7.a`, `7 a` all match `7.A`). Case- and accent-insensitive with `ILIKE` and `unaccent` if available, otherwise `ILIKE` only.
- Run `/codegen`; the web uses the generated hook.
- Before declaring done: read [AUTHORIZATION.md](../../docs/AUTHORIZATION.md); the new endpoint names its roles so `EndpointAuthorizationTests` passes without an exemption.

## Open questions

- **OQ-1** (closed 2026-12-07): staff don't find kolleger. `/medarbejdere/:id/skema` stays admin-only.
- **OQ-2** (closed 2026-12-07): an elev hit opens a new elev page, `/elever/:id` (see Phase 2). You search for an elev to contact their parents or look something up about them.
- **OQ-3** (closed 2026-12-07): yes, Mere shows "Senest besøgt" (Phase 1, step 4).
- **OQ-4** (closed 2026-12-07): yes, staff find elever in their own classes and open their page. "Own" uses the fravær rule (see Phase 2).
- **OQ-5** (closed 2026-12-07, sharpened 2026-12-09): staff see the same contact details as admins (name, phone, email, address). `AdresseBeskyttet` hides phone, email and address from everyone, admins included.

## Acceptance criteria

- [ ] At 360 px, every page in the desktop sidebar (including the footer links and Log ud) is reachable by touch for admin, staff, parent and board.
- [ ] The tabs match the table above, including the module fallbacks.
- [ ] Nothing on any tab page is wider than the phone, and nothing fixed sits under the bar.
- [ ] With the keyboard only: Mere opens, its items are reachable, Escape closes and focus returns. The tabs announce `aria-current`, the Mere button `aria-expanded`, and the sheet is a labelled dialog.
- [ ] The desktop sidebar at `lg` and up looks and works as before.
- [ ] Phase 2: the search returns only the caller's school and only what the role may see, with integration tests for each role and for tenant isolation.
