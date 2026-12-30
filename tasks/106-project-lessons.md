---
title: 'Projektundervisning: flere lærere og flere fag per lektion'
purpose: 'Scope lessons with several teachers and lessons that count towards several fag, both needed for projektbaseret undervisning.'
description: >-
  A SchemaSlot has one teacher, one aide and one course. Projektundervisning
  needs several teachers in one lektion and hours that count towards several
  fag (dansk + historie) for timetal and stå mål med.
status: 'Part 1 built 2026-12-30, part 2 ready'
---

# Projektundervisning: flere lærere og flere fag per lektion

## TL;DR

Friskoler run a lot of projekt and tværfaglig undervisning. Two things blocked entering it truthfully: a `SchemaSlot` has one `TeacherId` (plus one `AideId`), and one `CourseId`. A projekt with three teachers can't be entered, and a "Projekt" fag with category Fri counts for nothing in coverage, though it may cover dansk and historie. Allow several teachers per lektion, and let a fag split its hours over several subject categories.

## Built so far / Next

**Part 1 built 2026-12-30** (branch `feat/106-project-lessons`): **+ Tilføj lærer** in the lesson editor. Extra lærere count in conflicts, schedules, print, hours, the Excel reports, class membership, ugeplan access, fremmøde and vikardækning. The Untis import takes them along. How it works: [SCHEMA_FEATURES.md](../docs/SCHEMA_FEATURES.md#assigning-lessons).

Choices made while building:

- **A vikar for an extra lærer** is a row in `WeekPlanSlotSubstitute`, by the absent lærer. Taking that lærer off the lektion removes the booking from today on. Past weeks keep it.
- **Vikarer follow the person, not the seat.** When the main and an extra lærer change places, also through an Untis import or an undo of the school day, each keeps their own vikar, past weeks included.
- **One vikar covers one person per lektion.** Someone who already covers a lærer on it isn't offered for another.
- **A double booking counts whatever the seats are**: also when someone is lærer in one class and pædagog in another.
- **A vikar can't be deleted while a ugeplan names them**, in past weeks too. The message says so. Before, it failed with "Der opstod en fejl". Deleting them anyway would make the ugeplan say the absent lærer taught.
- **Each lærer gets the lektion's full length** in the hours reports. Someone who is both lærer and pædagog now has one row with the sum, not two.
- **The Untis file decides who the lærere are**, so an extra one it no longer has goes away on the next import. The preview shows it. A pædagog the file doesn't mention stays, as before.
- **"Tildel vikar" in the ugeplan still covers the main lærer only.** Vikarer for the others are shown there, with a link to Vikardækning.
- **The per-klasse AI import** ([25](25-schema-import.md)) still reads one lærer per lektion.

Left (Niels): the `migration-reviewed` label, then merge.

**Next: part 2**, in its own PR. Nothing is started.

Open, small: a vikar who loses a booking because the lærer was taken off the lektion isn't named on the screen, as they are when a lektion moves. Deleting a lektion has the same gap today.

## Context

- `SchemaSlot`: `CourseId`, `TeacherId` (required), `AideId` (optional). `ConflictDetectionService` checks teacher, aide, room and vikar.
- `Course.Category` (`SubjectCategory`) drives `ComplianceCoverageService`. `SubjectCategory.Fri` is excluded from coverage.
- Teacher views, hours reports, vikar cover and the ugeplan all assume one teacher per lektion.
- Multi-day emneuger are [94](94-hold-across-classes.md) (Særlig uge); this task is about the lessons inside them and weekly projekt timer.

## Proposed scope

### Part 1: several teachers

- Migration: a `SchemaSlotTeacher` join table (slot, staff). Keep `TeacherId` as the main teacher, so existing queries keep working; extra teachers go in the join.
- Lesson editor: **Tilføj lærer** below the teacher field.
- Conflict detection, teacher schema, hours reports and vikar include extra teachers. A sick extra teacher needs cover like the main one.

### Part 2: one fag, several categories

- On a fag: **Fordel timerne på flere fag** with a category and a share each (e.g. dansk 60 %, historie 40 %). Default: one category, as today.
- Shares are in percent and must add up to 100.
- Coverage and stå-mål-med count each share towards its category.

## Out of scope

- Student-level groups inside a projekt (needs [20](20-student-module.md)).
- Projekt planning, products and assessment.

## Decided (Niels, 2026-12-29)

- **Build both parts.** Part 1 first, each in its own PR.
- **Shares are in percent**, so they still hold when a lektion's length changes.
- **Before [57](57-migration-cli.md) is used**: old schemas have lektioner with two teachers, and the CLI should carry them as they are.
