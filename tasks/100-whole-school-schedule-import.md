---
title: 'Hele skolens skema fra Untis, Tabulex og andre skemaprogrammer'
purpose: 'Scope a whole-school import from timetabling tools (gp-Untis first, Tabulex second), read without AI, shown as a preview and applied as an update that can be repeated.'
description: >-
  Admin uploads one export from the school's timetabling tool. A deterministic
  parser per format reads time slots, klasser, fag, lærere, lokaler and
  lektioner for every klasse, matches them to existing records, shows a
  preview with differences, and applies it. Re-importing updates instead of
  duplicating. Untis (documented GPU/XML) first, Tabulex CSV second, the
  others (Lexon, tplan, GAS skema, PC-tavlen/Emos, Iterna) once a school
  sends a sample file. Follows the Lectio comparison 2026-12-22.
status: 'Proposed'
---

# Hele skolens skema fra skemaprogrammer

## TL;DR

Schools that build their schema in a timetabling tool (gp-Untis, Tabulex, Lexon, tplan, GAS skema, PC-tavlen/Emos, Iterna) keep using it. Lectio imports from all of them. Our [Skemaimport](25-schema-import.md) reads one klasse's printout with the EU language model, which works for a one-time move but not for 20 klasser every August and after every change. Add a **whole-school import**: one file, a deterministic parser per format, a preview of what changes, then apply. Running it again updates the schema instead of adding a second copy.

## Promise to schools: send us your file, we'll make it work

This is as much a sales promise as a feature. **Any school, whatever tool it uses, can import all its schemas itself, a few days after sending us a few samples.** Self-serve import (paste import, per-klasse AI import, the readers below) stays available and needs nothing from us; migration help is offered on top. The school should feel we're a partner who helps them, not a vendor with a list of supported formats, and it should save time on day one, not after a setup project.

- **What we ask for**: a few of the school's schemas as the CSV, PDF or Excel files their tool exports, not all of them. The more samples, and the more they vary (big and small klasser, samlæsning, aide, empty days, odd period times), the better the reader. The rest the school imports itself.
- **Snappy turnaround**: a reply the same day, and within a few working days the school can upload the rest on the website. With a deterministic parser and the neutral model below, a new format is mostly one reader and tests built from the samples.
- **Never a dead end in the app**: when an upload isn't a known format, the screen says "Send filen til os, så sørger vi for, at den kan indlæses" with one button that sends it to us (with the school's consent, see below). The per-klasse AI import is offered meanwhile, so they can start today.
- **First import feels instant**: preview within seconds, every klasse filled in one go, unmatched teachers and fag fixable in the preview without leaving it.
- **Say it publicly**: the landing page, the switching page ([101](completed/101-switching-pages.md)) and the free migration help ([56](56-free-migration-help.md)) say "Vi indlæser jeres skema fra Untis, Tabulex, Lexon, tplan eller hvad I bruger i dag". Update `web/src/content/features.ts` and the help article in the same PR as each phase.
- **Sample files are school data**: staff names and initials. They stay in the EU zone ([ai-data-boundary](../docs/adr/ai-data-boundary.md)): store them in EU storage only for building the reader, and say so in the request. **Before an AI model sees one, pseudonymise it locally** with [the tool](../api/tools/Skoleoverblikket.Pseudonymize/README.md) from [102](completed/102-local-pseudonymizer.md): names and initials become opaque identifiers, the layout stays. The pseudonymised copy goes only to a Scaleway model, never to Claude or GitHub ([decision 8](../docs/adr/ai-data-boundary.md)). Test fixtures are made up by hand in the same layout; delete the original when the reader ships. Check the sub-processor and purpose lists in the DPA ([89](89-dpa-v1-2.md)) cover this. See [switching-from-existing-systems](../docs/adr/switching-from-existing-systems.md) for why this is a priority.

## Context

- `SchemaImportService.SuggestAsync` (via `POST /api/v1/.../schemas/{schemaId}/import`): one schema, file is .csv/.xlsx/.pdf (`ScheduleFileReader`), LLM extracts lessons, `ScheduleMatcher` matches names to time slots, courses and staff, result is `ImportedSlotSuggestion`s the admin accepts in the schema builder. Reuse `ScheduleMatcher`; don't reuse the LLM step.
- [57 Migration CLI](57-migration-cli.md) plans a draft → plan → apply flow for one-time moves done by us. This task is the self-serve, repeatable version for one data type (the schema). Share the plan/diff idea; keep them separate tools.
- Shared lektioner (samlæsning, valgfag) are common in these exports. Until [94 Hold](94-hold-across-classes.md) is built they would show as teacher and room conflicts. Decide 94's model before building phase 2.
- Formats known so far (researched 2026-12-22):
  - **gp-Untis**: documented. Plain-text DIF/GPU files (GPU002 = lessons, others for teachers, klasser, rooms, fag) and an XML interface with a published XSD. Field order is in the Untis web help.
  - **Tabulex**: **Filer → Eksporter til CSV-fil** (per the SkoleIntra import guide). Column layout undocumented publicly; need a sample.
  - **Lexon, tplan, GAS skema, PC-tavlen (Emos), Iterna**: no public export docs. Lectio and SkoleIntra import from them, so exports exist. Need a real file per tool.
- Uploads: presigned with size per the security rules in [AGENTS.md](../AGENTS.md#security). Exports contain staff names and initials, no student data in the lesson files; don't accept files with student data (Untis student files) and say why.

## Proposed scope

### Phase 1: Untis (GPU002 + master data files, or XML)

- `ScheduleImportService` (new, owns the whole-school flow) with one parser per format behind a small `IScheduleFormatReader` only if a second format exists in the same PR; otherwise a plain static `UntisReader`. Parsers return a neutral model: time slots, klasser, fag, lærere (initials + name), lokaler, lektioner (klasse(r), fag, lærer, lokale, weekday, period).
- Matching: existing klasser, courses, staff and rooms by name or initials (`ScheduleMatcher`). Unmatched items are listed in the preview with **Opret** (create through the owning services: `StaffService`, `CourseService`, `RoomService`, klasse service) or **Vælg eksisterende**.
- Preview per klasse: lektioner to add, change and remove compared with the klasse's active schema, and conflicts. Nothing is written until **Indlæs skema**.
- Apply: one transaction, through the schema services' write methods (no direct `AppDbContext` writes from the controller). Remember each lektion's source key (Untis lesson number + period) so the next import updates it in place: `SchemaSlot.ExternalKey` (nullable), new migration.
- Time slots: Untis periods map to the school's `TimeSlotTemplate`. A mismatch (different period times) is shown and must be confirmed.
- Admin-only, `[Authorize(Roles = Roles.Admin)]`. Help article "Indlæs skema fra Untis" with where to find the export in Untis.

### Phase 2: Tabulex CSV

- Get a sample export from a pilot or prospect school, write `TabulexReader` against it, same preview and apply.

### Phase 3: the others, one per sample file

- Each new format only when a school sends a real export. Until then the help article points to the existing per-klasse AI import (print to PDF or Excel).

## Out of scope

- Export back to the timetabling tool.
- Students, hold memberships and parents from these files (CSV import and [23 STIL](23-stil-userdata-import.md) cover people).
- Automatic sync or scheduled imports; always a manual upload with preview.

## Open questions

- Which tools do our pilot schools and prospects actually use? Ask before phase 2; skip formats nobody uses.
- Untis: GPU text files or XML? XML has a schema and one file, but older Untis versions may only offer GPU. Ask a school which it can produce.
- When the import removes a lektion that has ugeplan content or a vikar on future dates, what happens: keep the `WeekPlanSlot`, warn, or block?
- Does a re-import replace the active schema or create a new one with a start date (for a mid-year change)?
- Paid feature, or part of Basis as a selling point against Lectio and Skoleintra ([PRICING.md](../docs/PRICING.md))?
