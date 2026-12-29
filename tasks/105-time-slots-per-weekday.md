---
title: 'Lektionstider der varierer per dag'
purpose: 'Scope letting a klasse have different time slots on different weekdays (short fredag, long onsdag).'
description: >-
  TimeSlot has no weekday, so every day of a klasse's schema has the same
  lektionstider. Add an optional weekday to TimeSlot and make the schema
  builder place lessons by clock time. Conflict detection already uses clock
  time.
status: 'Ready'
---

# Lektionstider der varierer per dag

## TL;DR

Many schools have a short fredag, a long onsdag with emnetimer, or a morgensamling only on mandag. Today time slots differ per klasse ([time slot inheritance](../docs/adr/time-slot-inheritance.md)) but not per day: `TimeSlot` has no weekday, so all days share one grid. Add an optional weekday to `TimeSlot` (null = every day). Conflict detection already compares clock time, so the main work is the schema builder grid and the time slot editor.

## Context

- `TimeSlot`: `ClassId`/`SchemaId`, `SortOrder`, `StartTime`, `EndTime`, `Label`, `IsBreak`. `SchemaSlot` has `TimeSlotId` + `Weekday`.
- `ConflictDetectionService` treats "same time" as clock overlap, not slot index ([SCHEMA_FEATURES.md](../docs/SCHEMA_FEATURES.md#conflict-detection)).
- Pages that render the grid as rows of time slots: `SchemaBuilderPage`, `ClassTimeSlotsPage`, `SchoolSettingsPage`, `SchoolSetupWizardPage`, plus staff, parent and print views, the ugeplan and vikar.
- Hours reports and coverage sum slot durations, so they work unchanged once each slot has its own times.

## Proposed scope

- Migration: `TimeSlot.Weekday` (`DayOfWeek?`). Null = every day, so existing data keeps working.
- A `SchemaSlot` may only use a time slot whose weekday is null or matches its own. Enforce it in the owning service.
- Works both on the school template (a short fredag set once for everyone) and on a klasse that differs from it. Inheritance stays as today.
- Time slot editor: per day, a question **Har denne dag andre tider?** (ja/nej). Ja copies the common times for that day so Hanne edits only the difference. No full per-day editor by default.
- Setup wizard: one question, **Er der en dag med andre tider?**, which leads to the same editor.
- Grid: when the days of a klasse don't share times, columns are placed by clock time (a calendar layout) instead of shared rows. A klasse where all days match keeps today's grid.
- Print: one A4 calendar with five day columns placed by clock time, like the screen.
- Phone views: the day view already shows one day, so it only needs the right time slots.
- Help article: update the lektionstider article.

## Out of scope

- Times that vary per week (A/B weeks). That's a dated schema or [93](93-cancelled-and-changed-lessons.md).

## Decided (Niels, 2026-12-29)

- **Set on the school template and per klasse.**
- **Print is one A4 calendar** placed by clock time, not a row per day.
