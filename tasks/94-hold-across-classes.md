---
title: 'Hold: lektioner på tværs af klasser'
purpose: 'Scope how one lektion can involve several klasser (valgfag, holddeling, sprog, samlæsning) without being entered twice or showing as a teacher conflict.'
description: >-
  Today a SchemaSlot belongs to exactly one klasse's Schema, so a lesson shared
  by 7.a and 7.b is entered twice and ConflictDetectionService flags the teacher
  as double-booked. This task links the klassers' slots with
  a shared id (decided 2026-12-29, instead of a Hold entity), so a shared
  lektion is entered and edited once. Found in the Lectio comparison 2026-12-22.
status: 'Ready'
---

# Hold: lektioner på tværs af klasser

## TL;DR

Small friskoler samlæser a lot: 1.–2. klasse together for idræt, 7.–9. klasse valgfag, a tysk hold drawn from two klasser. Lectio models this with hold. Our model can't: `SchemaSlot` belongs to one `Schema`, which belongs to one klasse. Entering the lesson in both klasser makes `ConflictDetectionService` report `TeacherDoubleBooked` and `RoomDoubleBooked`. Link the klassers' slots with a `SharedLessonId`, so a shared lektion is entered once, shows in every klasse's schema and counts once in teacher hours.

## Context

- `SchemaSlot`: `SchemaId`, `TimeSlotId`, `Weekday`, `CourseId`, optional `RoomId`, and the people on it in `SchemaSlotStaff`.
- `ConflictDetectionService` checks teacher, room, aide and substitute double-bookings across klasser.
- Time slots can differ per schema (time slot inheritance, see [SCHEMA_FEATURES.md](../docs/SCHEMA_FEATURES.md)). A shared lektion needs the klasser to share that time slot, or a rule for when they don't.
- `ReportsController` hours reports, `WeekPlanSlot` (per klasse), vikar cover and Stå mål med all assume one lektion = one klasse. Each must handle a shared lektion: hours count once, but Stå mål med counts for each klasse.
- Hold with only some students of a klasse (tysk vs. fransk) also need student membership, which ties into [20 Student module](20-student-module.md).
- [Skemaimport](25-schema-import.md) and future imports from Untis and other timetabling tools will contain such lessons.

## Decided (Niels, 2026-12-29)

- **Linked slots, not a Hold entity.** One `SchemaSlot` per klasse, grouped by `SharedLessonId`. Every per-klasse query keeps working, at M size. A `Hold` entity touches every schedule query, the builder, ugeplan and vikar. Revisit it if student-level hold is built ([20](20-student-module.md)).
- **An edit always applies to all klasser in the group.** No "kun denne klasse eller alle?". To make one klasse differ, take it out with **Fjern fra fælles**. This is also what stops the group from drifting.
- **Ugeplan text is shared**, both Beskrivelse and Lektier.
- **Parents see which klasser share the lektion.**

## Proposed scope

- Migration: `SchemaSlot.SharedLessonId` (nullable Guid).
- Schema builder: on a lektion, **Del med andre klasser** picks the klasser. Creates the matching slots in the other klassers' schemas for the same period: the schema whose `StartDate`–`EndDate` covers the source schema's dates, not whichever is active today (staff may be editing next term's schema). When a klasse has no such schema, or more than one, staff pick it in the dialog. Same weekday and time slot. Blocked, with a clear message, when a klasse has no matching time slot.
- Editing or moving a shared lektion, from any of its klasser, changes the whole group in one save, through the schema's owning service. **Fjern fra fælles** takes a klasse out of the group, and its copy is then a normal lektion. The editor names the other klasser, so staff can see what they change.
- Conflict detection: slots with the same `SharedLessonId` don't conflict with each other.
- Hours reports count a shared lektion once per teacher.
- Ugeplan: Beskrivelse and Lektier are shared: written once, shown for every klasse in the group. `WeekPlanService` owns the rule.
- Vikar: assigning a vikar to one covers the group. After [93](93-cancelled-and-changed-lessons.md), aflysning and lokale changes also apply to the group.
- Parents see the other klasser on the lektion ("Idræt, sammen med 7.b"). Klasse names only, never student names.

## Særlig uge (emneuge, temauge)

A second phase with its own PR. [100](100-whole-school-schedule-import.md) and [57](57-migration-cli.md) don't need it.

Emneuger mix students from several klasser into new hold for a week, and the normal schema pauses. Today a dated `Schema` (`StartDate`/`EndDate`) for that week already wins in `ActiveSchemas`, but only per klasse, and not every reader agrees: `AbsenceService` and `ClassMembershipService` filter on `StartDate` only, so the week schema and the year schema may both count.

- Build on the hold from this task: **Særlig uge** picks dates and klasser, then the admin builds the week's hold and lektioner once.
- For those dates, the klasser's normal schema is replaced, not added to. One rule in one place (extend `ActiveSchemas` to a date), used by every reader.
- Ugeplan, vikar, fravær and parent views show the special week.
- Don't create temporary klasser for hold: they would mix up student lists and parent links.
- Overlaps with [93](93-cancelled-and-changed-lessons.md) (cancelled and changed lektioner): build the special week as its own dated schema, as above, not as a set of changes. Default, not discussed with Niels.

## Out of scope

- Hold made of some students only (needs [20](20-student-module.md)).
- Automatic schedule generation.
