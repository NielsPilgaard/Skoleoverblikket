---
title: 'Klasser med flere klassetrin'
purpose: 'Scope letting one klasse span several klassetrin (e.g. 2.–3.) so timetal and stå-mål-med coverage check each trin.'
description: >-
  Class.GradeLevel is one number, so a 2.–3. klasse is checked against one
  klassetrin only. Turn it into a range and check coverage per trin, because
  subjects start at different trin (historie from 3., tysk from 5.).
status: 'Ready'
---

# Klasser med flere klassetrin

## TL;DR

Small friskoler often run aldersintegrerede klasser (0.–1., 2.–3., 4.–6.). This is allowed: minimumstimetal follows each student's klassetrin, not the klasse, and friskoler only have to stå mål med. Today `Class.GradeLevel` is one `int?` (0–10), so a 2.–3. klasse is checked against one trin, and historie (from 3.) is either always or never required. Make it a range and check coverage for every trin in it.

## Context

- `Class.GradeLevel` (`int?`, `[Range(0, 10)]` in `ClassesController`).
- `ComplianceCoverageService` groups slots by klasse and compares hours with the UVM timetal for that one `GradeLevel` (`Data/uvm-timetal/*.json`). `ClassGapKind.NoGradeLevel` flags classes without one.
- `GradeLevel` is also read by `AbsenceService`, `WeekPlanSuggestionService`, `ClassChatController`, `ImportsController` and `ReportsController`. Each needs a rule for a range (lowest trin, highest, or each).
- Imports ([25](25-schema-import.md), [100](100-whole-school-schedule-import.md)) see names like "2./3. kl" or "Mellemtrin".

## Proposed scope

- Migration: add `GradeLevelTo` (`int?`) next to `GradeLevel` (read as "from"). Null means a single trin. Existing data needs no change.
- Klasse form: **Klassetrin** stays one field, plus a checkbox **Klassen har flere klassetrin**, which shows **til** (to). Hanne should never see a range unless she asks for it.
- Coverage: for a range, check the klasse's hours against the timetal of each trin in it. Show gaps per trin: "2.–3.: historie mangler for 3. klassetrin".
- The other readers of `GradeLevel` pick the rule that fits and say which in a comment.
- Import: parse "2./3.", "2.-3." and "2+3" into a range.
- Help article: update the klasse article with the new checkbox.

## Out of scope

- Different hours for students of different trin within one lektion. Students of a mixed klasse get the same lessons. The check only says whether the plan holds for each trin.
- Hold across klasser: [94](94-hold-across-classes.md).

## Decided (Niels, 2026-12-29)

- **Statistics show one row per klasse**, with gaps listed per klassetrin inside it.

## Defaults (not discussed with Niels)

- A 0.–1. klasse is checked against the timetal of trin 0 and of trin 1, the same way as any other range. Børnehaveklassen gets no special case.
