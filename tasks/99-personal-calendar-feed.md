---
title: 'Personligt kalenderabonnement (iCal) med skema og kalender'
purpose: 'Scope a private subscribable iCal URL per login that puts the person''s own schema, vikartimer and school calendar into Google, Outlook or the phone''s calendar.'
description: >-
  Today CalendarController offers export.ics: a one-off download of school
  calendar entries only, no schema. This task adds a secret per-login feed URL
  (staff: own lektioner, vikartimer, school events; parents: ferie and events,
  plus school hours or lektioner if they turn them on) that calendar apps refresh. Token is revocable and the
  endpoint is anonymous with a rate limit. Found in the Lectio comparison
  2026-12-22.
status: 'Ready'
---

# Personligt kalenderabonnement

## TL;DR

Lectio users subscribe to their schedule in their own calendar app. We have `GET /api/v1/calendar/export.ics`, a download of school calendar entries, built by `IcsBuilder`. It has no lektioner and doesn't update. Add a private feed per login: staff get their own lektioner (with vikar cover and, after [93](93-cancelled-and-changed-lessons.md), aflysninger), parents get ferie, lukkedage and events and choose the rest themselves. A teacher's phone then shows "Dansk 3.a, lokale 12" without opening the app.

## Who needs what

- **Teachers**: "where am I next, and in which lokale?" next to private appointments.
- **Parents**: planning the family, so ferie, lukkedage, events and when the child is off. Every lektion for two children would drown a family calendar.
- **Limit**: calendar apps often refresh a subscribed feed only a few times a day. The feed never replaces notifications about same-day changes, and the page says so.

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
- Parents, one feed for all their children, with a checkbox per type on Min konto:

  | Checkbox | Default | Content |
  |---|---|---|
  | **Ferie og lukkedage** | On | Ferie, lukkedage and SFO closures |
  | **Arrangementer** | On | Other school calendar entries they can see |
  | **Skoledagens start og slut** | Off | One entry per child per school day: "Alma i skole", from first to last lektion |
  | **Alle lektioner** | Off | One entry per lektion: "Alma: Dansk" |

- Entries about one child start with the child's first name. The choices apply to all the parent's children, and changing them keeps the same link.
- No Beskrivelse or Lektier for anyone: free text can hold personal details, and the feed ends up in a third-party calendar.
- Stable `UID` per lektion and date, so calendar apps update instead of duplicating.

### UI

- **Min konto** → **Kalender på telefonen**: the link, copy button, the parents' checkboxes, short how-to for iPhone, Android/Google and Outlook. Help article in the same PR.

## Out of scope

- Two-way sync, or writing back to our calendar.
- Google/Microsoft API integrations; plain iCal URL only.

## Decided (Niels, 2026-12-29)

- **Different content per role**, and parents choose per type. Only Ferie og lukkedage and Arrangementer are on from the start.
- **One combined feed** for a parent with several children.
- **No ugeplan text** in the feed.
