---
title: 'Klasser page that works with many classes'
purpose: 'Make the Klasser page usable at 10–30 classes with real-world names, picked from prototypes before any code.'
description: >-
  The Klasser page is one flat accordion sorted by name. Past about ten classes, and with names like
  "Mellemtrinnet", "Bikuben" or "0.-1. kl. Sommerfuglene", it gets slow to scan and hard to use, worst on a phone.
  Phase 0 builds three or four layout prototypes as an artifact for Niels to pick from. Phase 1 builds the pick.
status: 'Ready'
---

# Klasser page that works with many classes

## TL;DR

- **Why**: [ClassesPage.tsx](../web/src/pages/ClassesPage.tsx) lists every class in one flat accordion, natural-sorted by name (`NaturalSortComparer` in `ClassesController`). One class can be open at a time. Its panel holds Skemaer (with ugeplan, fravær, copy and delete per schema) and, for admins, Adgang. With 10 or more classes, Hanne has to scroll and open classes one by one to find the right schema. Names that don't start with a grade ("Bikuben", "Mellemtrinnet", "Specialklassen") fall out of order and can't be grouped by eye.
- **Phase 0 (prototypes first, no app code)**: three or four layouts in one claude.ai artifact, filled with realistic data. Niels picks, and the pick and date go in this file.
- **Phase 1**: build the pick. Expect one PR. The API changes only if the pick needs data the page doesn't have today.
- Size M. Owner: Agent (Niels picks in phase 0).
- **With task 88**: [88](88-record-detail-pages.md) adds a class page `/klasser/:id` (and pages for medarbejder and lokale). The panel's contents likely move there, leaving this task the list. Run both phase 0s in one artifact.

## Today

- `GET /api/v1/classes` returns `ClassDto(Id, Name, Description, GradeLevel, IsAccessibleToCurrentUser)`. `GradeLevel` is optional (0–10), so classes can be grouped by grade. Schemas load per class when its panel opens.
- Staff don't see every class today: `GetAll` drops classes with `ClassPermission` rows that don't include them, and both projections set `IsAccessibleToCurrentUser` to `true`. That contradicts docs/AUTHORIZATION.md ("Read all classes and their schemas") and search, which returns every class to staff. Phase 1 fixes the list (see below). Admins also create, edit and delete classes, and grant access on the Adgang tab.
- Which class is open is kept in `localStorage` (`classes-expanded`). `?classId=` opens a class's panel (used by search in Mere, task 86). `?classId=&action=new-schema` also opens the create-schema form (from the dashboard).
- No search, no grouping, no sign of which class has a running schema, how many elever it has or who teaches it, until you open it.

## Phase 0: prototypes

Read the design topic of the artifacts guide, then publish one artifact with three or four clearly labelled options (A, B, C, …), each shown at desktop width and at 360 px. Use static Tailwind HTML in the app's look, no real data. The mock school has about 22 classes. Mix grade names (`0.a`, `5.b`, `9.x`), cross-grade names (`0.-1. kl. Sommerfuglene`, `Mellemtrinnet`), named groups with no grade (`Bikuben`, `Specialklassen`), one class with no schema, one with two schemas (current and next school year), and one class the staff user can't edit.

Directions to cover (each option may combine them):

- **Grouped list**: sections by school stage (Indskoling 0–3, Mellemtrin 4–6, Udskoling 7–9/10, "Uden klassetrin") from `GradeLevel`, with a search or filter field at the top.
- **Cards or grid**: one tile per class showing the running schema, its dates and how many elever, with direct buttons for Skema, Ugeplan and Fravær, so most visits need no panel at all.
- **List + detail page**: a compact searchable list where a row opens the class page from task 88 (schemaer, ugeplan, fravær, adgang, elever), and nothing expands in place. `/klasser/:id` doesn't exist yet, so if this is picked, Niels also decides with the pick: either 87 phase 1 waits for 88 phase 1, or rows open something that exists today (the running schema, or the old panel) until 88 ships. Record that choice next to the pick.
- **Table**: sortable columns (navn, klassetrin, aktivt skema, elever, lærere), the same pattern as the person list from task 67 (`web/src/components/ui/list/`).

Each option shows: the staff view (classes they can't edit are marked or set apart), the empty state, a search with no hits, and where "Opret klasse" and the per-class menu (Rediger, Slet) go. Point out what Hanne (admin, laptop) and Thomas (teacher, phone) each do in two taps or fewer.

Put the link here when it's published, then stop until Niels picks.

**Pick**: _not made yet_.

## Phase 1: build the pick

Starts only once the pick above is recorded.

- **Staff see every class**: `GET /api/v1/classes` returns every class to staff, with `IsAccessibleToCurrentUser` from `ClassPermissionService` (true for admins and for classes the user may edit under `EditClass`). This matches docs/AUTHORIZATION.md and search. Move the read into a class service per AGENTS.md, and add integration tests: staff with and without a permission row on a restricted class, admin, and tenant isolation.
- Reuse the shared list parts (`DataTable`, `ListToolbar`, `useListControls`) where they fit, rather than a new list component.
- Data the page lacks (running schema per class, elev count, teachers) comes from one list endpoint with a projection, not a request per class. Owned by a class service if one exists by then, else add the read to the controller's existing query, following the AGENTS.md rules for changed endpoints.
- Keep `?classId=` (opens that class, or redirects to `/klasser/:id` once 88 ships) and `?classId=&action=new-schema` working.
- Works at 360 px with no sideways scroll. Staff can't reach admin actions.
- E2E: one `classes.spec.ts` flow (admin finds a class by search or group, opens its running schema; staff sees a class they can't edit marked as such). Update any test that uses `class-expand-*`.
- Feature card in [features.tsx](../web/src/content/features.tsx): update if its copy or screenshot shows the old page.
