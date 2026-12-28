---
title: 'Conflicts for the right period, and one rule for when a skema runs'
purpose: 'Make conflict detection correct for skemaer planned ahead, and give the whole API one answer to which lektioner run on a date.'
description: >-
  Conflict detection compares a skema with whatever runs today, so planning next
  year misses real conflicts and shows false ones. Compare by overlapping period
  instead. Then replace 19 date filters in 11 files, which disagree on what a
  missing start or end date means, with one shared rule.
status: 'Completed'
---

# Conflicts for the right period, and one rule for when a skema runs

## TL;DR

- Found in the 2026-12-26 architecture review. Phase 0 was reproduced with an integration test on commit 1bb77058.
- Phase 0 fixes conflicts for future skemaer. Phase 1 gives every feature the same rule for skemaer without dates.
- Size M. Owner: Agent. Decided by Niels 2026-12-26: a skema without dates always runs.

## Built 2026-12-28

Both phases, on branch `feat/109-running-lektioner`. The rule is in [ActiveSchemas.cs](../../api/Skoleoverblikket.Api/Services/ActiveSchemas.cs) and described in [SCHEMA_FEATURES.md](../../docs/SCHEMA_FEATURES.md#when-a-skema-runs).

Choices made:

- Skemaer for the same klasse don't conflict with each other. They are drafts or versions, and the klasse only follows one at a time.
- A klasse can now have a dated skema and a draft without dates running at once. The ugeplan, faglig dækning, the UVM report and links use one: the one that starts latest, with undated ones last. Schedules, hours, the other Excel reports and vikardækning count all of them.
- Kontaktbog: when no staff belong to the klasse today, for example between two skoleår, a parent's message notifies the admins. Before, teachers from old skemaer got it.
- "Aktiv nu" in the web app follows the same rule.
- Without a chosen skema, the ugeplan still picks the one running today, not in the week shown. That is a separate change, added to [79](../79-architecture-deepening-round-1.md) phase 1.

## Phase 0: Conflicts compare periods (S)

Real-time conflict detection is the core of the product ([schema-conflict-detection](../../docs/adr/schema-conflict-detection.md)). [ConflictDetectionService.cs](../../api/Skoleoverblikket.Api/Services/ConflictDetectionService.cs) loads the other skemaer that run **today**, whatever period the edited skema covers:

| Case | Expected | Today |
|---|---|---|
| Two skemaer for the same future period, same teacher and time | 1 conflict | 0 |
| A skema for next year and one that ends before it starts, same teacher and time | 0 conflicts | 1 |

So a school that plans next year in spring gets wrong answers both ways.

- [x] Compare with skemaer whose period overlaps the edited skema's period.
- [x] Treat a missing start or end date on either skema as open-ended (see the decision in Phase 1).
- [x] Two skemaer for the **same** klasse are often drafts or versions of each other. Decide in the PR whether they count, and write the choice in [SCHEMA_FEATURES.md](../../docs/SCHEMA_FEATURES.md#conflict-detection).
- [x] Changing a skema's dates refreshes the conflicts shown in the schema builder.
- [x] Filter weekday and teacher, aide or room in SQL, so an edit doesn't load every lektion in the school ([80](../80-local-load-testing.md)).
- [x] Integration tests for both rows above, overlapping by one day, and missing dates.

## Phase 1: One rule for "runs on this date" (M)

A skema without dates currently **doesn't run** in conflict detection (as the other skema), a teacher's own skema, the ugeplan, Excel reports and stå mål med. It **does run** in vikardækning, staff absence, fremmøde and klassechat membership. `StatsController` does both. `ContactThreadsController.GetRelevantStaffIdsAsync` ignores dates, so teachers from old skemaer can be notified about a student.

**Decided (Niels, 2026-12-26): a skema without dates always runs.** A missing start or end date is open-ended. A school that skips the dates still expects its skema to work.

- [x] One shared query for lektioner running on a date or in a period, used by StatsController, WeekPlanController, ActiveSchemas, ComplianceCoverageService, ConflictDetectionService, ExcelReportBuilder, ScheduleService, AbsenceService, ClassMembershipService, StaffAbsenceService, SubstituteService and ContactThreadsController.
- [x] Callers pass the date. "Today" is the Danish date, from [79](../79-architecture-deepening-round-1.md) phase 2. Build on that if it has shipped, otherwise use `SchoolDayCalendar.Today()`.
- [x] Staff to notify in the kontaktbog come from `ClassMembershipService` plus class permissions.
- [x] Integration test: a skema without dates gives the same answer in the teacher's skema, vikardækning and conflicts.

## Done when

Only the shared query compares a skema's dates with another date, and `/verify` and `/test` pass. Check by reading the hits from this search, which also finds aliases (`s.StartDate`) and dates copied to other names (`SchemaStart`):

```bash
grep -rnE "\b(StartDate|EndDate|SchemaStart|SchemaEnd)\b[^=]*( [<>]=? | (==|is) null)" api/Skoleoverblikket.Api --include=*.cs
```

Hits on calendar entries and absences are fine, and so is the check in `SchemasController` that a skema starts before it ends.
