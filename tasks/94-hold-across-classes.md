---
title: 'Hold: lektioner på tværs af klasser'
purpose: 'Scope how one lektion can involve several klasser (valgfag, holddeling, sprog, samlæsning) without being entered twice or showing as a teacher conflict.'
description: >-
  Today a SchemaSlot belongs to exactly one klasse's Schema, so a lesson shared
  by 7.a and 7.b is entered twice and ConflictDetectionService flags the teacher
  as double-booked. This task adds a way to link one lektion across klasser.
  Design needs a decision first: linked slots vs. a Hold entity. Found in the
  Lectio comparison 2026-12-22.
status: 'Proposed'
---

# Hold: lektioner på tværs af klasser

## TL;DR

Small friskoler samlæser a lot: 1.–2. klasse together for idræt, 7.–9. klasse valgfag, a tysk hold drawn from two klasser. Lectio models this with hold. Our model can't: `SchemaSlot` belongs to one `Schema`, which belongs to one klasse. Entering the lesson in both klasser makes `ConflictDetectionService` report `TeacherDoubleBooked` and `RoomDoubleBooked`. Decide on a model, then build it so a shared lektion is entered once, shows in every klasse's schema and counts once in teacher hours.

## Context

- `SchemaSlot`: `SchemaId`, `TimeSlotId`, `Weekday`, `CourseId`, `TeacherId`, optional `RoomId` and `AideId`.
- `ConflictDetectionService` checks teacher, room, aide and substitute double-bookings across klasser.
- Time slots can differ per schema (time slot inheritance, see [SCHEMA_FEATURES.md](../docs/SCHEMA_FEATURES.md)). A shared lektion needs the klasser to share that time slot, or a rule for when they don't.
- `ReportsController` hours reports, `WeekPlanSlot` (per klasse), vikar cover and Stå mål med all assume one lektion = one klasse. Each must handle a shared lektion: hours count once, but Stå mål med counts for each klasse.
- Hold with only some students of a klasse (tysk vs. fransk) also need student membership, which ties into [20 Student module](20-student-module.md).
- [Skemaimport](25-schema-import.md) and future imports from Untis and other timetabling tools will contain such lessons.

## Options (decide during planning)

**(a) Linked slots.** Keep one `SchemaSlot` per klasse, and add a `SharedLessonId` that groups them. Conflict detection ignores double-bookings within the same group. Editing one slot edits the group.
- Pro: every existing per-klasse query keeps working.
- Con: the group can drift (one slot edited outside the group logic). Hours reports must dedupe.

**(b) Hold entity.** `Hold` (name, klasser, optional students), and a `SchemaSlot` can belong to a Hold instead of a klasse's schema. Class schedule views pull in the Hold's slots.
- Pro: one row per lektion; matches how schools talk; ready for student-level hold.
- Con: touches every schedule query, the schema builder grid, ugeplan and vikar code. L-sized.

Recommendation to test in planning: (a) first, with hold names as a label. It fixes the conflict and double entry, which is today's pain, at M size.

## Proposed scope (for option a)

- Migration: `SchemaSlot.SharedLessonId` (nullable Guid).
- Schema builder: on a lektion, **Del med andre klasser** picks the klasser. Creates the matching slots in the other klassers' schemas for the same period: the schema whose `StartDate`–`EndDate` covers the source schema's dates, not whichever is active today (staff may be editing next term's schema). When a klasse has no such schema, or more than one, staff pick it in the dialog. Same weekday and time slot. Blocked, with a clear message, when a klasse has no matching time slot.
- Conflict detection: slots with the same `SharedLessonId` don't conflict with each other.
- Hours reports count a shared lektion once per teacher.
- Ugeplan: Beskrivelse and Lektier entered once show for all klasser in the group. Decide whether that's shared or per klasse.
- Vikar: assigning a vikar to one covers the group.

## Særlig uge (emneuge, temauge)

Emneuger mix students from several klasser into new hold for a week, and the normal schema pauses. Today a dated `Schema` (`StartDate`/`EndDate`) for that week already wins in `ActiveSchemas`, but only per klasse, and not every reader agrees: `AbsenceService` and `ClassMembershipService` filter on `StartDate` only, so the week schema and the year schema may both count.

- Build on the hold from this task: **Særlig uge** picks dates and klasser, then the admin builds the week's hold and lektioner once.
- For those dates, the klasser's normal schema is replaced, not added to. One rule in one place (extend `ActiveSchemas` to a date), used by every reader.
- Ugeplan, vikar, fravær and parent views show the special week.
- Don't create temporary klasser for hold: they would mix up student lists and parent links.
- Overlaps with [93](93-cancelled-and-changed-lessons.md) (cancelled and changed lektioner): decide during planning whether a special week is a set of changes or its own schema.

## Out of scope

- Hold made of some students only (needs [20](20-student-module.md)).
- Automatic schedule generation.

## Open questions

- How often do our target schools samlæse? Ask the pilot schools for one week of their real schema.
- When a teacher edits one klasse's copy, should it ask "kun denne klasse eller alle"?
- Do parents of 7.a see that 7.b is in the same lektion?
