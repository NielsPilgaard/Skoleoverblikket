---
title: 'Import goes through the services that own the data'
purpose: 'Make the self-serve import follow the same rules as the rest of the app, and make its matching reusable for new formats.'
description: >-
  ImportsController (801 lines) creates staff, rooms, klasser, students, parents
  and board members itself, so rules in the owning services are skipped. Move
  matching and warnings into one import service that writes through the owning
  services, ready for the migration CLI and whole-school import.
status: 'Completed'
---

# Import goes through the services that own the data

## TL;DR

- Found in the 2026-12-26 architecture review. Import is a school's first real use of the product, and switching is a priority ([switching-from-existing-systems](../../docs/adr/switching-from-existing-systems.md)).
- Do it before [57](../57-migration-cli.md), which calls these endpoints, so the CLI builds on the final rules.
- Size M. Owner: Agent. No change to the import screens.

## Context

[ImportsController.cs](../../api/Skoleoverblikket.Api/Controllers/ImportsController.cs) has only `AppDbContext` and the tenant. It misses what the rest of the app does:

- The onboarding checklist isn't refreshed after importing staff, rooms or klasser, so it can show finished steps as open until its cache expires.
- Phone numbers and postal codes aren't checked or normalised as they are when edited (`ContactValidation`).
- Its admin rule for staff is a separate copy of the one in `StaffService`.

## Steps

- [x] One import service owns matching, create or update, and warnings per row. A staff row with an email matches on email only, and a new email creates a new person, even when the name exists. Name is used only for rows without an email, and only when it's unambiguous. That is how `ImportStaff` works today. The controller only binds and maps.
- [x] Writing goes through the owning services: `StaffService`, `RoomService`, `BoardMemberInvitationService` or a board member service, and a class service (create it, and move `ClassesController` writes there).
- [x] The owning services get methods that take many rows and save once. Don't save per row, and keep an import all-or-nothing.
- [x] Students and parents: do them with [79](../79-architecture-deepening-round-1.md) phase 5, which creates their owning services. Whichever ships first builds them.
- [x] Invalid phone numbers and postal codes give a row warning and are left empty. They never stop the import.
- [x] Refresh the onboarding checklist once per import.
- [x] Matching rules are pure functions, so [100](../100-whole-school-schedule-import.md) can reuse them for teachers, rooms and klasser.
- [x] Integration tests: importing the same file twice changes nothing, a row without an email whose name matches two staff gives a warning, a row with a known name but a new email creates a new person and leaves the existing one unchanged, a bad phone number gives a warning, and onboarding shows the step as done.

## Done when

The import code creates no entities itself, and `/verify` and `/test` pass.

## Built (2026-12-29)

- `ImportService` reads the rows, matches them with the pure rules in `ImportMatcher` and collects warnings. The owners save: `ClassService` and `ParentService` (new), `StudentService`, `StaffService`, `RoomService` and `BoardMemberInvitationService`, each with one `ImportAsync` for many rows.
- Students and parents are done here, so most of [79](../79-architecture-deepening-round-1.md) phase 5 is too. `ClassesController`, `StudentsController` and `ParentsController` no longer use `AppDbContext`.
- The OpenAPI spec and the import screens are unchanged.

Choices the spec left open:

- **A parent without an email** is matched by name among the elev's own parents. Before, every import of the same sheet added them again.
- **A match on several records** (two lokaler, elever or klasser with the same name, or an email used twice) skips the row with a warning. Before, it picked the first or added one more. For elever, guessing could link a parent to another family's child.
- **An invalid phone number or postal code on an existing person** keeps the old value. Only a new person gets an empty field.
- **An empty or unknown role** leaves an existing staff member's role alone. Before, it made a pædagog a lærer.
- **A refused admin change** (your own, or the last admin) gives a row warning instead of being ignored silently.
- **Board member emails** are saved in lower case, as invitations do. Otherwise inviting an imported member added them a second time.
