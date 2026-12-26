---
title: 'One service owns skemaer, lektioner and lektionsstruktur'
purpose: 'Fix three bugs that lose lektioner or block deletion, by giving one service sole ownership of the schema tables.'
description: >-
  Copying a skema with its own lektionsstruktur gives a copy whose lektioner are
  invisible and are deleted when the original changes, and deleting such a skema
  returns 500. Fix those first, then move Schema, SchemaSlot, TimeSlot and
  TimeSlotTemplate into one service, with a single move/swap operation for the
  schema builder.
status: 'Phase 0 built, Phase 1 and 2 ready'
---

# One service owns skemaer, lektioner and lektionsstruktur

## TL;DR

- Found in the 2026-12-26 architecture review. The three bugs in Phase 0 were reproduced with integration tests on commit 1bb77058.
- Phase 0 fixes the bugs and repairs existing data. Phase 1 moves the logic into one service. Phase 2 makes moving a lektion one request. Each phase is its own PR.
- Size M. Owner: Agent. Do it before [100](100-whole-school-schedule-import.md), which writes to the same tables, and [105](105-time-slots-per-weekday.md), which adds a weekday to time slots.

## Context

The rule nobody owns: **a lektion (`SchemaSlot`) may only use a time slot that its skema uses**, meaning the skema's own, else the klasse's, else the school's ([time-slot-inheritance](../docs/adr/time-slot-inheritance.md)). `SchemaSlot.TimeSlotId` cascades on delete, so removing a time slot removes every lektion pointing at it, in any skema.

[SchemasController.cs](../api/Skoleoverblikket.Api/Controllers/SchemasController.cs) and [TimeSlotsController.cs](../api/Skoleoverblikket.Api/Controllers/TimeSlotsController.cs) write these tables directly. Time slots are created in nine places and lektioner in four. [TimeSlotService.cs](../api/Skoleoverblikket.Api/Services/TimeSlotService.cs) only reads.

## Phase 0: Fix the bugs (S)

- [x] **Copy loses lektioner.** `Copy` and `CopyToClass` create new time slots but keep the source's `TimeSlotId` on the copied lektioner. They don't show in the copy's grid, and saving the original's lektionsstruktur deletes them. Map old time slot ids to new ones.
- [x] **Copy to another klasse.** When the source uses its klasse's time slots, the target klasse doesn't have them. Give the copy its own time slots in that case.
- [x] **Delete returns 500.** Deleting a skema that has its own time slots fails on the `TimeSlots.SchemaId` foreign key. Delete its lektioner and time slots with it, in one transaction.
- [x] **Repair existing data.** Find lektioner whose time slot belongs to another skema or klasse. Point them at the matching time slot (same start and end time) in the skema's own structure. Report those without a match instead of deleting them. If this becomes a migration, it needs the `migration-reviewed` label from Niels.
- [x] Integration tests: copy within a klasse, copy to another klasse, edit the original after copying, delete a skema with its own time slots.

### Built (2026-12-26, branch `feat/108-skema-module`)

- `SchemaService` owns `Schema` and copies and deletes its lektioner and time slots. `TimeSlotService.GetUsedAsync` answers which time slots a skema uses.
- A copy shares the time slots when the target klasse already uses the same ones, and otherwise gets its own. That also covers a source on the school's time slots copied to a klasse with its own.
- A lektion that isn't in the source's own grid is left out of the copy.
- Deletion is fixed on the foreign keys (`TimeSlots.SchemaId` and `ClassId` now cascade). Deleting a klasse with its own time slots failed for the same reason, so it is fixed too.
- The migration `Repair_Copied_Schema_TimeSlots` repairs existing data. A lektion with no matching time slot, or whose cell already has a lektion, stays as it is, and its id is printed as a warning when the migration runs.

Left (Niels): the `migration-reviewed` label, then look for that warning in the migration output after the deploy. A lektion listed there disappears if the skema it was copied from is deleted or gets a new lektionsstruktur, so fix those first.

## Phase 1: One owner (M)

- [ ] One service is the only writer of `Schema`, `SchemaSlot`, `TimeSlot`, `TimeSlotTemplate` and `TimeSlotTemplateBreak`. Extend or absorb `TimeSlotService`. If it passes ~500 lines, split lektionsstruktur from skemaer.
- [x] Both copy endpoints use one method.
- [ ] Placing a lektion checks that the time slot is one the skema uses and isn't a break. Today any time slot id is accepted.
- [ ] **Saving a lektionsstruktur keeps its lektioner.** Replacing the time slots of a skema or klasse removes the old rows, and the cascade takes the lektioner with them. `ClassTimeSlotsPage` doesn't warn about it. Update unchanged time slots in place, and ask before saving when lektioner would be lost, saying how many.
- [ ] **Switching lektionsstruktur moves the lektioner along.** When a skema or klasse gets its first own time slots, its lektioner still point at the inherited ones and vanish from the grid. When it is reset to the standard (saved with an empty list), the cascade deletes them. In both cases, point the lektioner at the matching time slot (same start and end time) in the structure the skema uses after the save, with the same warning for those without a match. A change at klasse level covers every skema that inherits from it. Integration tests for both directions, at skema and klasse level.
- [ ] Backup and restore of the school's time slots move along. Restore returns a fixed Danish message instead of the exception text.
- [ ] Neither controller injects `AppDbContext`. `TestDataBuilder` creates these entities through the service.
- [ ] Update [docs/FEATURES.md](../docs/FEATURES.md).

## Phase 2: Move and swap in one request (S)

[SchemaBuilderPage.tsx](../web/src/pages/SchemaBuilderPage.tsx) `handleDragEnd` moves a lektion by sending a save and a delete at the same time. If the save fails, the delete still runs and the lektion is gone. A swap sends two saves whose answers can arrive in the wrong order. Read from the code, not reproduced.

- [ ] One endpoint moves a lektion to a cell, swapping if the cell is taken, in one save. It returns lektioner and conflicts like `UpsertSlot`.
- [ ] A move keeps the lektion's id where possible, so ugeplan content attached to it follows. Check what a move does to `WeekPlanSlot` today.
- [ ] SchemaBuilderPage uses it, and puts the lektion back if the request fails.
- [ ] Integration tests for move and swap. Extend the schema builder e2e spec with a drag.

## Done when

No controller writes these tables, the three bugs have tests, and `/verify` and `/test` pass.
