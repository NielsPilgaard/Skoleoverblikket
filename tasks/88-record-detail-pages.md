---
title: 'Detail pages for klasse, medarbejder and lokale'
purpose: 'Give every record search can find its own page with the few actions people search for it to do, picked from prototypes before any code.'
description: >-
  A search hit for a class, a medarbejder or a lokale opens a list or a full week schema, not a page about that record.
  Add /klasser/:id, /medarbejdere/:id and /lokaler/:id: who or what it is, what it's doing today, and the three to five
  actions people most often search for it to do. The elev card from task 86 is the model and gets aligned. Phase 0 is
  prototypes for Niels to pick from.
status: 'Ready'
---

# Detail pages for klasse, medarbejder and lokale

## TL;DR

- **Why**: search in Mere (task 86) finds klasser, medarbejdere, lokaler and elever. Only an elev opens a page about itself (`/elever/:id`). A class opens its panel on Klasser, and a medarbejder or lokale opens its week schema. People search for a record to *do* something ("is 2.b's lokale free now?", "call Thomas, he's sick", "what does 5.a have now?"), and a week grid on a phone answers none of that quickly.
- **What**: one page per kind, phone-first: a header (name, key facts), **I dag** (what's happening now and next), then three to five large action buttons, then links to the full views (week schema, print). Hanne must find each action without training.
- **Phase 0**: prototypes in one artifact. Niels confirms which actions each page gets and picks a layout. **Phase 1**: build it, then point search hits and other links at the new pages.
- Size L (three pages and their read endpoints). Owner: Agent (Niels picks in phase 0).
- **With task 87**: 87 revamps the Klasser *list*, and the class panel likely becomes this task's `/klasser/:id`. Run both phase 0s together in one artifact, so the list and the class page are picked as a pair.

## Who sees what

Same scope as search (`SearchService`, docs/AUTHORIZATION.md):

| Page | Admin | Staff |
|---|---|---|
| `/klasser/:id` | Every class, all actions | Every class. Edit actions only where `ClassPermissionService` allows. |
| `/medarbejdere/:id` | Yes | No. Search doesn't return staff to staff, and the route stays admin-only. Revisit if staff should find colleagues' phone numbers. |
| `/lokaler/:id` | Yes | Yes |

Parents and board members get none of these (redirect like `SchoolStaffRoute`).

## Candidate actions (Niels confirms in phase 0)

Proposals ordered by likely use. Each prototype shows them, and Niels strikes, adds or reorders.

**Klasse** (`/klasser/:id`)
- I dag: the current and next lesson (fag, lærer, lokale) from the running schema.
- Fremmøde i dag (`/fravaer/fremmoede/:classId`), Ugeplan (`/klasser/:id/ugeplan`), Skema (the running schema, read-only for those who can't edit).
- Elever (list, each to the elev card) and Lærere (from the schema's lessons). Admins see the full list. Staff see the list only in classes they may open elev cards for (`EditClass`, the same rule as `GET /api/v1/students/{id}` and search), so a class they can't edit shows no Elever section rather than links that 404.
- Skriv til forældrene (Beskeder, with the parent module) and Klassechat.
- Admin: Rediger, Adgang, Nyt skema, Udskriv. The other schemas (next school year, old ones) are listed further down.

**Medarbejder** (`/medarbejdere/:id`, admin)
- I dag: where they are now and their lessons today, or "Fraværende" with the reason if registered.
- Ring and Skriv e-mail (`Staff.Phone`, `Staff.Email`), as on the elev card.
- Meld fravær → starts vikardækning for their lessons (the existing flow, prefilled).
- Skema (`/medarbejdere/:id/skema`), Udskriv. Classes they teach, each to its class page.
- Rediger and Klasseadgang further down.

**Lokale** (`/lokaler/:id`)
- I dag: **Ledigt nu** or **Optaget til 10:15 (5.a, dansk)**, then free periods today.
- Skema (`/lokaler/:id/skema`), Udskriv, and Kapacitet and Beskrivelse when set.
- Admin: Rediger.
- No booking: there is no room booking today. A prototype may show where it would go, marked as a later idea.

**Elev** (`/elever/:id`, exists): align the header and action layout with the pick. Consider adding I dag (fremmøde today) only if it's cheap.

## Phase 0: prototypes

Read the design topic of the artifacts guide. Publish one artifact (shared with task 87's phase 0) with two or three layout options for the detail pages, each showing all three kinds at 360 px and at desktop width, filled with realistic data: a teacher who is absent today, a lokale that's busy now, a class with no running schema. Show the staff view of a class they can't edit. Put the link here, then stop until Niels picks.

**Pick**: _not made yet_.

## Phase 1: build

Starts only once the pick above is recorded.

- **API**: one read endpoint per kind (`GET /api/v1/classes/{id}/overview`, `/staff/{id}/overview`, `/rooms/{id}/overview`, or names that match the existing controllers) returning the header facts and today's lessons in one projection. They live in the owning feature's service, or a new `ScheduleTodayService` if "now and next from the running schemas" is shared by all three. Use Danish local time for "now" (see task 79 on UTC vs Danish today). Role attributes on each endpoint. Integration tests per role plus tenant isolation, in one `RecordDetailPagesTests.cs`.
- **Web**: `ClassPage`, `StaffPage`, `RoomPage` in `web/src/pages/`, sharing the header/I dag/action layout with `StudentPage` (extract it only once two pages use it). Tailwind only, buttons at least 44 px, no sideways scroll at 360 px.
- **Links**: `searchHitPath` in [recordSearch.ts](../web/src/components/nav/recordSearch.ts) opens the new pages. The elev card's class link, the Medarbejdere and Lokaler list rows, and task 87's class list do too. Old schema URLs keep working.
- **Sidebar/landing**: no new sidebar routes. Update the feature card if one describes search.
- **E2E**: extend `bottom-bar.mobile.spec.ts`. Search a class, a lokale and (as admin) a medarbejder, land on its page, check I dag shows and one action leads where it should.
