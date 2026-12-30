---
title: 'Projektundervisning: flere personer og flere fag per lektion'
purpose: 'Scope lessons with several people and lessons that count towards several fag, both needed for projektbaseret undervisning.'
description: >-
  A lektion now has one list of people instead of a teacher and an aide field.
  Still open: hours that count towards several fag (dansk + historie) for
  timetal and stå mål med.
status: 'Part 1 built 2026-12-30, part 2 ready'
---

# Projektundervisning: flere personer og flere fag per lektion

## TL;DR

Friskoler run a lot of projekt and tværfaglig undervisning. A lektion can now have several people on it (part 1). It still has one fag, so a "Projekt" fag with category Fri counts for nothing in coverage, though it may cover dansk and historie. Part 2 lets a fag split its hours over several subject categories.

## Built so far / Next

**Part 1 built 2026-12-30** (branch `feat/106-project-lessons`, PR #270): the lesson editor has one **Personale** list with **+ Tilføj person**, instead of a lærer and a pædagog field. Everyone on it counts in conflicts, schedules, print, hours, the Excel reports, class membership, ugeplan access, fremmøde and vikardækning. How it works: [SCHEMA_FEATURES.md](../docs/SCHEMA_FEATURES.md#assigning-lessons).

Choices made while building:

- **One list, no main lærer** (Niels, 2026-12-30). `SchemaSlotStaff` replaces `TeacherId` and `AideId`, which are gone. The list keeps its order, and at least one person is required, of any role.
- **A vikar covers a person, not a seat** (`WeekPlanSlotSubstitute`, by the absent person). Taking someone off a lektion removes their vikarer from today on, and the skema and the Untis preview name them. Past weeks keep theirs, and the ugeplan still lets you remove them.
- **"Tildel vikar" in the ugeplan covers anyone on the lektion.** With several people on it, you first pick who is absent.
- **One vikar covers one person per lektion.** Someone who already covers another person on it isn't offered.
- **A vikar can't be deleted while a ugeplan names them**, in past weeks too, and the message says so. Deleting them anyway would make the ugeplan say the absent person taught.
- **Each person gets the lektion's full length** in the hours reports.
- **The Untis file decides who the lærere are**, so one it no longer has goes away on the next import, and the preview shows it. Pædagoger and vikarer on the lektion stay, since the file may not mention them.
- **The per-klasse AI import** ([25](25-schema-import.md)) still reads one lærer per lektion. It replaces the first lærer and keeps everyone else.
- **The migration drops a vikar with nobody to cover**: one booked for the pædagog seat on a lektion that no longer has a pædagog.

Left (Niels): the `migration-reviewed` label, then merge.

**Next: part 2**, in its own PR. Nothing is started.

Open, small: deleting a lektion doesn't name the vikarer it removes, as moving one does.

## Context

- `SchemaSlot` has a `CourseId` and a list of people (`SchemaSlotStaff`).
- `Course.Category` (`SubjectCategory`) drives `ComplianceCoverageService`. `SubjectCategory.Fri` is excluded from coverage.
- Multi-day emneuger are [94](94-hold-across-classes.md) (Særlig uge); this task is about the lessons inside them and weekly projekt timer.

## Proposed scope

### Part 1: several people

Built, see above.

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
