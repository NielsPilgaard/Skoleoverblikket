---
title: 'Prøveplanlægning: terminsprøver og folkeskolens prøver'
purpose: 'Scope planning of terminsprøver and FP9/FP10 days: which klasser sit which prøve when, in which lokale, with which tilsyn, shown to students'' parents and staff.'
description: >-
  Admin plans prøve days for 8.–10. klasse: prøve, date, time, lokaler,
  tilsynsførende staff. Lektioner affected that day are marked aflyst or
  changed. Parents and staff see the plan. No censor or grade handling.
  Flagged for planning: only schools with an udskoling need it. Found in the
  Lectio comparison 2026-12-22.
status: 'Proposed'
---

# Prøveplanlægning

## TL;DR

**Flagged for planning: is it worth it for our market?** Lectio plans exams with censors, because gymnasier live by them. For our schools it's smaller: friskoler with a 9. klasse hold terminsprøver (December, March) and the folkeskolens prøver in May–June. Today that's a Word document and a mail. Many of our target friskoler stop at 6. or 7. klasse and wouldn't use this at all. Decide in planning, after checking how many pilot schools have an udskoling.

## Arguments to weigh

For:
- Prøve weeks break the normal schema for the whole udskoling. Schools need to tell parents and staff, and to cover lektioner for teachers who are tilsyn.
- Builds directly on [93](93-cancelled-and-changed-lessons.md) (aflyste lektioner) and [96](96-room-and-resource-booking.md) (room bookings).

Against:
- A few days a year, for some schools only.
- The official prøveplan, censors and grades go through STIL and Prøvebanken / the national systems, not us. Grades are out of scope ([PRD.md](../docs/PRD.md#out-of-scope)).
- Can be done today with a calendar entry plus a message.

## Proposed scope (if built)

- `ExamSession` (name like "Terminsprøve december", date range) with `ExamSitting`: prøve (dansk skriftlig, matematik …), date, start and end, klasser, lokaler, tilsyn (staff list).
- Publishing the session marks the affected klasser's lektioner as aflyst (via [93](93-cancelled-and-changed-lessons.md)) and books the lokaler (via [96](96-room-and-resource-booking.md)). Saving a draft changes nothing in schedules. These cancellations don't send `LessonCancelled`; the publication notice covers them. Teachers pulled in as tilsyn show up in the vikar page as absent from their lektioner.
- Parents of the klasser and the staff see the plan in their schedule and calendar; one notification when published: one per person (in-app and email), listing the sittings and aflyste lektioner for their klasser or themselves, not one per lektion.
- Print view per day for the notice board.
- Owned by a new `ExamPlanService`.

## Out of scope

- Censors, grades, prøve registrations with STIL, særlige prøvevilkår.
- Mundtlige prøver with per-student time slots (could reuse [37](37-parent-teacher-signup.md)'s slot model later).

## Open questions

- How many pilot and target schools have 8.–10. klasse? Efterskoler would care more.
- Is a simpler version enough: a calendar entry type "Prøve" that links klasser and cancels their lektioner?
