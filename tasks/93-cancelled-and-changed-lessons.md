---
title: 'Aflyste og ændrede lektioner for forældre og lærere'
purpose: 'Scope a way to mark a lektion as aflyst or changed for one date, show it in every schedule view and tell the people affected.'
description: >-
  New per-date status on WeekPlanSlot: aflyst, or changed (other room, other
  time is out of scope). Shown in red or amber in class, staff, room and parent
  schedule views, and sent as a notification to the klasse's parents and the
  teacher. Vikar cover keeps working as today. Found in the Lectio comparison
  2026-12-22.
status: 'Proposed'
---

# Aflyste og ændrede lektioner

## TL;DR

Lectio marks a cancelled or changed lesson in the schedule and tells the students and parents affected. We can put a vikar on a lektion (`WeekPlanSlot.SubstituteTeacherId`), but nothing says "this lektion doesn't happen on Tuesday" or "it's in the gym this time". Parents find out from a message, or not at all. Add a per-date **aflyst** flag and a per-date **lokale** override on `WeekPlanSlot`, show both in every schedule view, and send one notification per change to the klasse's parents and the teacher.

## Context

- Per-date state already lives on `WeekPlanSlot` (one row per klasse, ISO week and `SchemaSlot`), owned by `WeekPlanService`. It has `Description`, `Lektier`, `OverrideCourse`, `SubstituteTeacher`, `SubstituteAide`. No cancel flag, no room override.
- `NotificationType` already has `WeekPlanChanged` and `SubstituteAssigned`. A new `LessonCancelled` type gets its own opt-out via `NotificationPreference`.
- `StaffAbsenceService` lists affected lektioner per absence. The admin chooses between a vikar and aflyst there: when no vikar is free, "Aflys lektionen" is the honest outcome.
- [41 Uncovered lesson tracking](41-uncovered-lesson-tracking.md) counts affected lektioner with no vikar. An explicit aflyst flag makes that count exact, because it tells "aflyst on purpose" apart from "forgot to assign".

## Proposed scope

### Backend

- `WeekPlanSlot.IsCancelled` (bool) and `WeekPlanSlot.OverrideRoomId` (nullable). New migration via `/add-migration`.
- `WeekPlanService.CancelLessonAsync(klasseId, week, schemaSlotId, reason?)` and `RestoreLessonAsync(...)`: load, set, save once, then notify. Cancelling clears any vikar on that slot.
- `WeekPlanService.SetRoomOverrideAsync(...)`: room conflicts for that date go through `ConflictDetectionService` (it already knows `SubstituteDoubleBooked`, add the room case for overrides).
- The schedule projections in `ScheduleService` (klasse, staff, room) and the parent views return `IsCancelled` and the effective room for the dates shown.
- Who may cancel: admins, and staff with edit rights on the klasse (`EditClassRequirement`). Read [AUTHORIZATION.md](../docs/AUTHORIZATION.md) first.

### Frontend

- Aflyst lektion: struck through, red label "Aflyst" in every schedule view, on phones too. Changed lokale: amber label with the new room.
- From the staff absence page: per affected lektion, **Aflys** next to the vikar picker.
- In the ugeplan cell: **Aflys lektion** / **Genåbn lektion**, and **Skift lokale**.
- Update the help articles for vikardækning and ugeplan in the same PR.

### Notifications

- `LessonCancelled` to the klasse's parents, the teacher (and aide) and the vikar assigned to that slot, if any, in-app plus email. `CancelLessonAsync` reads the vikar before it clears the assignment, so the vikar never keeps a cover notice for a lektion that isn't held. A day with several cancellations for one klasse sends one email listing them, not one per lektion.
- Lokale change: in-app only, no email (low urgency).

## Out of scope

- Moving a lektion to another time or day (a one-off schema change). Bigger: it needs conflict checks across klasser for that date. Revisit if schools ask.
- SMS (out of scope in the PRD).
- A change log of the schema template itself.

## Open questions

- Should a cancelled lektion count as "lost" in Stå mål med ([20](20-staa-maal-med-fase3.md)) and in [41](41-uncovered-lesson-tracking.md)? Probably yes, shown separately from "no vikar".
- Do parents get a notice for a lokale change at all, or only staff?
- Reason text: free text shown to parents, or no reason? Free text risks health details ("Hanne er syg"), so maybe a fixed list.
