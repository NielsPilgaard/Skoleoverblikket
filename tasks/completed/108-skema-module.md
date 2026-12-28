---
title: 'One service owns skemaer, lektioner and lektionsstruktur'
purpose: 'Fix three bugs that lose lektioner or block deletion, by giving one service sole ownership of the schema tables.'
description: >-
  Copying a skema with its own lektionsstruktur gives a copy whose lektioner are
  invisible and are deleted when the original changes, and deleting such a skema
  returns 500. Fix those first, then move Schema, SchemaSlot, TimeSlot and
  TimeSlotTemplate into one service, with a single move/swap operation for the
  schema builder.
status: 'Completed'
---

# One service owns skemaer, lektioner and lektionsstruktur

## TL;DR

- Found in the 2026-12-26 architecture review. The three bugs in Phase 0 were reproduced with integration tests on commit 1bb77058.
- Phase 0 fixes the bugs and repairs existing data. Phase 1 moves the logic into one service. Phase 2 makes moving a lektion one request. Each phase is its own PR.
- Size M. Owner: Agent. Do it before [100](../100-whole-school-schedule-import.md), which writes to the same tables, and [105](../105-time-slots-per-weekday.md), which adds a weekday to time slots.

## Context

The rule nobody owns: **a lektion (`SchemaSlot`) may only use a time slot that its skema uses**, meaning the skema's own, else the klasse's, else the school's ([time-slot-inheritance](../../docs/adr/time-slot-inheritance.md)). `SchemaSlot.TimeSlotId` cascades on delete, so removing a time slot removes every lektion pointing at it, in any skema.

[SchemasController.cs](../../api/Skoleoverblikket.Api/Controllers/SchemasController.cs) and [TimeSlotsController.cs](../../api/Skoleoverblikket.Api/Controllers/TimeSlotsController.cs) write these tables directly. Time slots are created in nine places and lektioner in four. [TimeSlotService.cs](../../api/Skoleoverblikket.Api/Services/TimeSlotService.cs) only reads.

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

- [x] One service is the only writer of `Schema`, `SchemaSlot`, `TimeSlot`, `TimeSlotTemplate` and `TimeSlotTemplateBreak`. Extend or absorb `TimeSlotService`. If it passes ~500 lines, split lektionsstruktur from skemaer.
- [x] Both copy endpoints use one method.
- [x] Placing a lektion checks that the time slot is one the skema uses and isn't a break. Today any time slot id is accepted.
- [x] **Saving a lektionsstruktur keeps its lektioner.** Replacing the time slots of a skema or klasse removes the old rows, and the cascade takes the lektioner with them. `ClassTimeSlotsPage` doesn't warn about it. Update unchanged time slots in place, and ask before saving when lektioner would be lost, saying how many.
- [x] **Switching lektionsstruktur moves the lektioner along.** When a skema or klasse gets its first own time slots, its lektioner still point at the inherited ones and vanish from the grid. When it is reset to the standard (saved with an empty list), the cascade deletes them. In both cases, point the lektioner at the matching time slot (same start and end time) in the structure the skema uses after the save, with the same warning for those without a match. A change at klasse level covers every skema that inherits from it. Integration tests for both directions, at skema and klasse level.
- [x] Backup and restore of the school's time slots move along. Restore returns a fixed Danish message instead of the exception text.
- [x] Neither controller injects `AppDbContext`. `TestDataBuilder` creates these entities through the service.
- [x] Update [docs/FEATURES.md](../../docs/FEATURES.md).

### Built (2026-12-27, branch `feat/108-schema-owner`)

- Two services, since one would pass 500 lines. `SchemaService` owns `Schema` and `SchemaSlot`. `TimeSlotService` owns `TimeSlot`, `TimeSlotTemplate` and its breaks, and may move or delete lektioner when a lektionsstruktur changes.
- `TimeSlotService.ReplaceAsync` is one rule for skema, klasse and school. The API answers 409 with the number of lektioner that would be lost, and saves only when `?deleteLessons=<number>` covers it, so a yes to one deletion can't delete more.
- The setup wizard and Skoledag under Indstillinger follow the same rule. The task only named skema and klasse, but saving Skoledag deleted every lektion on the school's time slots. The fixed warnings on both pages are gone: the dialog only shows when something is lost.
- **Fortryd seneste ændring** updates rows that still exist instead of deleting and recreating them. Otherwise it would have wiped every klasse's ugeplan, now that a save keeps the lektioner.
- A lektion that was already outside its skema's grid is left alone when its time slot survives, and isn't counted.
- `LoadSeed` still writes the tables directly, in bulk, for load tests.

Open, not part of this phase:

- Changing the times themselves (08:00 to 08:10, or 45 to 50 minutes) still loses the lektioner, after asking. Matching on the lektion's number in the day would keep them.
- **Fortryd seneste ændring** puts every lektion back as it was before the last save of Skoledag, so lektioner added or changed since are lost, without a question.

## Phase 2: Move and swap in one request (S)

[SchemaBuilderPage.tsx](../../web/src/pages/SchemaBuilderPage.tsx) `handleDragEnd` moves a lektion by sending a save and a delete at the same time. If the save fails, the delete still runs and the lektion is gone. A swap sends two saves whose answers can arrive in the wrong order. Read from the code, not reproduced.

- [x] One endpoint moves a lektion to a cell, swapping if the cell is taken, in one save. It returns lektioner and conflicts like `UpsertSlot`.
- [x] A move keeps the lektion's id where possible, so ugeplan content attached to it follows. Check what a move does to `WeekPlanSlot` today.
- [x] SchemaBuilderPage uses it, and puts the lektion back if the request fails.
- [x] Integration tests for move and swap. Extend the schema builder e2e spec with a drag.

### Built (2026-12-27, branch `feat/108-move-lektion`)

- `POST /classes/{classId}/schemas/{schemaId}/slots/{slotId}/move` (`SchemaService.MoveSlotAsync`). Both lektioner keep their id in a move and in a swap.
- Before this, a move created a new lektion and deleted the old one, so its ugeplan text, files and vikarer were deleted. A swap left the ugeplan text in the old cell, on the wrong lektion. Now ugeplan text, files and fag follow the lektion.
- **Choice:** vikarer from this week on are removed from a moved or swapped lektion, since they were booked for the old time. Earlier weeks keep theirs. The vikar isn't notified, but the builder lists the removed bookings from today on until the admin closes the list.
- A lektion outside the skema's grid can be moved into an empty cell, but can't be swapped with a visible one.
- **Known limit:** a ugeplan row has no date or time of its own, only its lektion's. After a move, vikarer and ugeplan from earlier weeks show at the new time, and a vikar from earlier in the current week is removed. Fixing it means storing the date and time on the row.
- When the save fails, the grid goes back to what was last saved and says "Lektionen blev ikke flyttet. Prøv igen."

## Done when

No controller writes these tables, the three bugs have tests, and `/verify` and `/test` pass.
