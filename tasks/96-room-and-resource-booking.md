---
title: 'Booking af lokaler og ressourcer'
purpose: 'Scope one-off bookings of a lokale or a shared item (iPad-vogn, projektor, minibus) by staff, checked against the schema and other bookings.'
description: >-
  Staff book a lokale or ressource for a date and time outside the schema.
  Bookings conflict-check against schema lektioner in that room and other
  bookings, show in the room's schedule view and can be cancelled by the
  booker or an admin. Found in the Lectio comparison 2026-12-22.
status: 'Ready'
---

# Booking af lokaler og ressourcer

## TL;DR

Lectio lets staff book a room or an item for one occasion. We only know rooms through the schema: `SchemaSlot.RoomId`, with `RoomDoubleBooked` conflicts. A teacher who wants the gym on Thursday afternoon, or the iPad cart for 3rd lektion, asks in the staff room or a shared spreadsheet. Add bookings: a lokale or ressource, a date, a time span, a note. Check against schema lektioner and other bookings, and show them in the room view.

## Context

- `Room` (`Name`, `Description`, `Capacity`), owned by `RoomService`. `ScheduleService.GetRoomScheduleAsync` gives a room's weekly lektioner.
- `ConflictDetectionService` checks room double-bookings within the schema only.
- `CalendarEntry` is for school-wide events (with recurrence) and isn't tied to rooms.
- Per-date room overrides for lektioner are proposed in [93](93-cancelled-and-changed-lessons.md). A lektion moved into a room must conflict with a booking there and the other way round.

## Proposed scope

- `Resource` (name, optional description), for things that aren't rooms. Admin manages the list on the existing rooms page, as a second section **Ressourcer**. Owned by `RoomService`, or a new `BookingService` if it passes ~500 lines.
- `Booking`: room or resource, date, start and end time (free, not only time slots, since SFO and afternoons don't follow time slots), note, booked by. Owned by `BookingService`.
- Conflicts: a room booking conflicts with a schema lektion in that room on that date (unless that lektion is aflyst, after [93](93-cancelled-and-changed-lessons.md)) and with other bookings. A resource booking conflicts only with other bookings. Show the conflict and block; no override.
- Staff can book; the booker and admins can cancel. Parents and board never see bookings.
- Views: the room schedule view shows bookings next to lektioner. A **Book** button there and on the phone. A **Mine bookinger** list.
- Help article "Book et lokale".

## Out of scope

- Recurring bookings (every Thursday). Those belong in the schema.
- Approval flows. Admins can cancel, that's enough for a 25-person staff.
- Parent or external bookings (renting the hall).

## Decided (Niels, 2026-12-29)

- **All staff can book, SFO included**, through the same flow and with no special rules.
- **A booking notifies nobody.** It shows in the lokale's schedule, and conflicts are blocked.
