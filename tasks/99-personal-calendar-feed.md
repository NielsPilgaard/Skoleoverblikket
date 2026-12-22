---
title: 'Personligt kalenderabonnement (iCal) med skema og kalender'
purpose: 'Scope a private subscribable iCal URL per login that puts the person''s own schema, vikartimer and school calendar into Google, Outlook or the phone''s calendar.'
description: >-
  Today CalendarController offers export.ics: a one-off download of school
  calendar entries only, no schema. This task adds a secret per-login feed URL
  (staff: own lektioner, vikartimer, school events; parents: each child's
  schema and events) that calendar apps refresh. Token is revocable and the
  endpoint is anonymous with a rate limit. Found in the Lectio comparison
  2026-12-22.
status: 'Proposed'
---

# Personligt kalenderabonnement

## TL;DR

Lectio users subscribe to their schedule in their own calendar app. We have `GET /api/v1/calendar/export.ics`, a download of school calendar entries, built by `IcsBuilder`. It has no lektioner and doesn't update. Add a private feed per login: staff get their own lektioner (with vikar cover and, after [93](93-cancelled-and-changed-lessons.md), aflysninger), parents get their children's schema, and everyone gets school events and holidays. The phone's calendar then shows "Dansk 3.a, lokale 12" without opening the app.

## Context

- `CalendarController.ExportIcs` → `IcsBuilder.Build(entries)`: calendar entries with recurrence and excluded dates.
- `ScheduleService.GetStaffScheduleAsync` / `GetClassScheduleAsync` return weekly lektioner. `SchoolDayCalendar` knows school days vs. ferie and lukkedage. `WeekPlanSlot` holds per-date vikar cover.
- Calendar apps can't send a Keycloak JWT, so the feed must be reachable by URL alone. That makes it an anonymous endpoint with a secret token: see the security rules in [AGENTS.md](../AGENTS.md#security) (rate limit policy, fixed Danish error text) and [AUTHORIZATION.md](../docs/AUTHORIZATION.md).

## Proposed scope

### Security (read first)

- `CalendarFeedToken`: random 32-byte token, stored hashed, one per login and school, owned by a new `CalendarFeedService`. Shown once with a copy button; **Lav nyt link** revokes the old one.
- `GET /api/v1/calendar-feed/{token}.ics`: `[AllowAnonymous]`, its own rate limit policy, resolves token → login → tenant at the boundary, then applies the same role rules as the logged-in views. A token for a parent only ever returns that parent's children's klasser.
- The token never reaches logs. `UseHttpLogging()` logs `RequestPath` at Information and ships it to Grafana, so the feed route is excluded from HTTP logging or its token segment is replaced with `***` before logging. A test calls the feed and asserts the token is absent from the captured logs.
- No personal data beyond what the person already sees: no other staff's phone numbers, no student names except the parent's own children. Lektioner show fag, klasse, lokale and teacher name.
- Token dies when the login loses its role at the school (staff removed, parent unlinked) and when the school is deleted (`SchoolDeletionService`).
- A test in the tenant-isolation suite: a token from school A returns nothing from school B. `EndpointAuthorizationTests` lists the anonymous endpoint with its reason.

### Content

- Window: 2 weeks back, 8 weeks ahead, so the feed stays small.
- Staff: own lektioner (as teacher or aide), lektioner they cover as vikar, minus ones covered by someone else; school calendar entries.
- Parents: each child's klasse schema on school days, school calendar entries, SFO closures.
- Stable `UID` per lektion and date, so calendar apps update instead of duplicating.

### UI

- **Min konto** → **Kalender på telefonen**: the link, copy button, short how-to for iPhone, Android/Google and Outlook. Help article in the same PR.

## Out of scope

- Two-way sync, or writing back to our calendar.
- Google/Microsoft API integrations; plain iCal URL only.

## Open questions

- Should the feed include Beskrivelse/Lektier from the ugeplan? Useful, but it puts more text in a third-party calendar.
- One feed per child or one combined feed for a parent with two children?
