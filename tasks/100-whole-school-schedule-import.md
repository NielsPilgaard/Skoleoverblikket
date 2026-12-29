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
status: 'Phase 1 (Untis) built 2026-12-29. Phase 2 waits for a real export and task 94'
---

# Hele skolens skema fra skemaprogrammer

## TL;DR

Schools that build their schema in a timetabling tool (gp-Untis, Tabulex, Lexon, tplan, GAS skema, PC-tavlen/Emos, Iterna) keep using it. Lectio imports from all of them. Our [Skemaimport](25-schema-import.md) reads one klasse's printout with the EU language model, which works for a one-time move but not for 20 klasser every August and after every change. Add a **whole-school import**: one file, a deterministic parser per format, a preview of what changes, then apply. Running it again updates the schema instead of adding a second copy.

**Phase 1 is built**, see [Phase 1 as built](#phase-1-as-built-2026-12-29). Left: the `migration-reviewed` label (Niels), a try with a Danish school's export, and phases 2 and 3.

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
- Shared lektioner (samlæsning, valgfag) are common in these exports. Until [94 Hold](94-hold-across-classes.md) is built they would show as teacher and room conflicts. 94's model is decided (linked lektioner). Build 94 before phase 2, and until then list shared lektioner in the preview instead of reporting them as conflicts.
- Formats known so far (researched 2026-12-22):
  - **gp-Untis**: documented. Plain-text DIF/GPU files (GPU002 = lessons, others for teachers, klasser, rooms, fag) and an XML interface with a published XSD. Field order is in the Untis web help.
  - **Tabulex**: **Filer → Eksporter til CSV-fil** (per the SkoleIntra import guide). Column layout undocumented publicly; need a sample.
  - **Lexon, tplan, GAS skema, PC-tavlen (Emos), Iterna**: no public export docs. Lectio and SkoleIntra import from them, so exports exist. Need a real file per tool.
- Uploads: presigned with size per the security rules in [AGENTS.md](../AGENTS.md#security). Exports contain staff names and initials, no student data in the lesson files; don't accept files with student data (Untis student files) and say why.

## Proposed scope

### Phase 1: Untis (GPU002 + master data files, or XML)

- `ScheduleImportService` (new, owns the whole-school flow) with one parser per format behind a small `IScheduleFormatReader` only if a second format exists in the same PR; otherwise a plain static `UntisReader`. Parsers return a neutral model: time slots, klasser, fag, lærere (initials + name), lokaler, lektioner (klasse(r), fag, lærer, lokale, weekday, period).
- Matching: existing klasser, courses, staff and rooms by name or initials (`ScheduleMatcher`). Unmatched items are listed in the preview with **Opret** (create through the owning services: `StaffService`, `CourseService`, `RoomService`, klasse service) or **Vælg eksisterende**.
- Before the preview, one question: **Fra hvilken dato?** See Decided.
- Preview per klasse: lektioner to add, change and remove compared with the klasse's active schema, and conflicts. Nothing is written until **Indlæs skema**.
- Apply: one transaction, through the schema services' write methods (no direct `AppDbContext` writes from the controller). Remember each lektion's source key (Untis lesson number + period) so the next import updates it in place: `SchemaSlot.ExternalKey` (nullable), new migration.
- Time slots: Untis periods map to the school's `TimeSlotTemplate`. A mismatch (different period times) is shown and must be confirmed.
- Admin-only, `[Authorize(Roles = Roles.Admin)]`. Help article "Indlæs skema fra Untis" with where to find the export in Untis.

### Phase 2: the first other format a school sends

- We don't know yet which tools our schools use, so the first real export decides the format. Tabulex CSV is the likely one. Write its reader against the sample, same preview and apply.

### Phase 3: the others, one per sample file

- Each new format only when a school sends a real export. Until then the help article points to the existing per-klasse AI import (print to PDF or Excel).

## Phase 1 as built (2026-12-29)

**Importer data** → **Skema** (`ScheduleImportController`, `ScheduleImportService`, `ScheduleImportPlan`, `UntisReader`), help article `skema-untis.md`. Where it differs from the scope above, and why:

- **GPU001, not GPU002.** GPU002 lists lessons without day and period; GPU001 is the timetable ([Untis web help](https://webhelp.untis.com/HTML/WebHelp/uk/untis/hid_export.htm)). Names come from GPU003 to GPU006. The student files GPU010, GPU015 and GPU017 are refused, in the browser too.
- **No clock times in any GPU file.** Period 3 means the school's 3rd lektion. A number the school doesn't have must be answered, and the preview shows the times.
- **`SchemaSlot.ExternalKey` is the lesson number only**, without the period, so a lektion that moves in Untis is still the same one here and its ugeplan follows.
- **Answers are remembered** (`ScheduleImportMatch`), so the second import asks nothing. For a klasse only "Tag ikke med" is remembered, because 3A is another klasse after årsrul. "Tag ikke med" is an extra answer next to Opret and Vælg eksisterende.
- **A lektion holds one lærer and one pædagog, and a klasse one lektion at a time.** Extra lærere and parallel lektioner are listed as left out. [106](106-project-lessons.md) and [94](94-hold-across-classes.md) make room for them.
- **Shared lektioner** are listed apart in the preview. The skemabygger still shows them as double bookings until 94.
- **Past ugeplan weeks** that disappear with a lektion are part of the warning too, not only future ones. The confirmation covers exactly the list shown: if an ugeplan changes what is lost, the admin sees the new list first.
- **Later start date**: ugeplan content and vikarer from that day follow into the new skema. The ugeplan showed today's skema for every week, so each day now shows the skema the klasse follows that day. A new skema can start on any weekday.
- **Empty lokale or pædagog in the file** keeps what the lektion has, as in the other imports.

Still open:

- **A Danish school's file.** Four of the demo schools that come with Untis 2027 have been through the whole import, twice each: read, saved, and nothing changed the second time. Lesson numbers are reused across the week, as the matching expects. To export more: `Untis.exe <copy of a .untis file> /exp001=GPU001.TXT` (also 003 to 006; the demo schools are in `C:\Users\Public\Documents\Untis`). They are Untis' files, so don't commit them.
- **Many lærere per lektion.** In the lower secondary demo school (ability groups), most lektioner have more than one lærer and only one comes along. [106](106-project-lessons.md) part 1 matters for schools like that.
- **Lektioner every other week.** GPU001 doesn't say which week a lektion is in, and a skema here is the same every week. So A and B weeks both come along every week, and can show as double bookings (they do in the Bavarian demo school). GPU002 has the week group in field 12, if skemaer ever get alternating weeks.
- **The export guide** follows the Danish Untis 2027 from **Filer** to saving the files. The box after each button (separator, quotes, UTF-8) needs only **OK**: the reader takes the defaults. The Danish exports in Untis (KMD Educa Personale, KMD Studica, Ludus, Trio) are for other systems and no shortcut.
- **"Send filen til os" is a link to the contact form**, not an upload. Sending the file from the app means storing staff names with us, which needs consent text, EU storage, deletion and a look at the DPA. Niels decides if it's worth it before phase 2.
- **XML** isn't read, see Defaults.

## Out of scope

- Export back to the timetabling tool.
- Students, hold memberships and parents from these files (CSV import and [23 STIL](23-stil-userdata-import.md) cover people).
- Automatic sync or scheduled imports; always a manual upload with preview.

## Decided (Niels, 2026-12-29)

- **Re-import asks for a start date.** Today or earlier updates the klasse's current skema in place. A later date creates a new skema from that date and ends the old one the day before, so a klasse still follows one skema at a time.
- **Lektioner with content are removed after a warning.** When the import removes a lektion with ugeplan content or a vikar on future dates, the preview lists it with the dates and what is lost. **Indlæs skema** confirms once. No block, and no lektioner left behind.
- **Part of Basis**, not an add-on. Say so on the landing page card and in [PRICING.md](../docs/PRICING.md) when phase 1 ships.

## Defaults (change if a school's file says otherwise)

- Untis: read the GPU text files first, because older versions may not offer XML. Add XML only if a school can't produce GPU files.
