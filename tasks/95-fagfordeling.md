---
title: 'Fagfordeling: hvem underviser i hvad, før skemaet lægges'
purpose: 'Scope a planning step where the school decides teacher, klasse, fag and lektioner per week for next skoleår, and the schema builder then fills against that plan.'
description: >-
  New planning view: a grid of klasser × fag with teacher and weekly lektioner,
  checked against UVM timetal and each teacher's planned hours. The schema
  builder shows what's left to place per teacher and klasse. Replaces the
  spreadsheet schools use each spring. Found in the Lectio comparison 2026-12-22.
status: 'Ready'
---

# Fagfordeling

## TL;DR

Every spring the leader decides next year's fagfordeling: who teaches dansk in 3. klasse, how many lektioner per week, how many hours each teacher ends up with. Today that's a spreadsheet, and the schema is built from it by hand. Lectio and most timetabling tools have this step. We only report hours after the schema exists (`ReportsController`). Add a fagfordeling grid (klasse × fag → teacher + lektioner per week) that is checked against UVM minimumstimetal and teacher hours, and let the schema builder show "still to place" against it.

## Context

- `ReportsController` exports teacher hours, hours per course and UVM comparisons from the placed schema (`hours/staff.xlsx`, `hours/courses.xlsx`, `uvm-minimumstimetal.xlsx`). `UvmTimetableService` holds the UVM timetal per grade.
- `Staff` has no planned-hours field (no norm, no part-time fraction).
- `Course.Category` (`SubjectCategory`) maps a course to a UVM subject.
- Schemas are per klasse and per skoleår (`Schema.StartDate` / `EndDate`). The fagfordeling is per skoleår too.
- Thomas (the leader in [PERSONAS.md](../docs/PERSONAS.md)) does this; Hanne builds the schema from it.

## Proposed scope

### Data

- `TeachingAssignment` (fagfordeling row): skoleår, klasse, course, teacher, optional aide, lektioner per week. Owned by a new `TeachingAssignmentService`.
- Published or not, per skoleår. Unpublished rows are never returned to non-admins.
- `Staff.PlannedWeeklyLektioner` (nullable): the target the leader plans against. Not a legal working-time calculation.

### Views

- **Fagfordeling** page (admin): rows are klasser, columns or groups are fag. Each cell: teacher + lektioner. Totals per teacher on the side (planned vs. assigned), and per klasse against UVM timetal, with the same colours as Stå mål med.
- Copy last year's fagfordeling as the starting point, moving each klasse one grade up.
- Next to lektioner per week, the calculated hours per year, compared with the UVM timetal.
- **Vis for medarbejdere** publishes the skoleår's fagfordeling. After that each teacher sees their own rows.
- Its own Excel export (reuse `ExcelReportBuilder`).

### Schema builder

- Side panel: for the klasse being built, each fagfordeling row with "placed X of Y". When a course is dragged in, the teacher from the fagfordeling is preselected.
- A placed lektion that doesn't match the fagfordeling is allowed, and shown as a difference, never blocked.

## Out of scope

- Arbejdstidsregler, forberedelsesfaktorer and the like. This is a planning count of lektioner, not a working-time agreement.
- Automatic schema generation from the fagfordeling (see [21 AI schema suggestions](21-ai-suggestions-for-schema.md), which could use it later).
- Hold across klasser, until [94](94-hold-across-classes.md) is built.

## Decided (Niels, 2026-12-29)

- **Unit:** the leader types lektioner per week. Hours per year are calculated and shown next to it.
- **Teachers see their own fagfordeling only when the leader has published it** with **Vis for medarbejdere**.
- **Today's Excel exports of hours stay.** They show the placed schema, the fagfordeling shows the plan.

A real spreadsheet from a school would still help with the layout, but the task doesn't wait for one.
