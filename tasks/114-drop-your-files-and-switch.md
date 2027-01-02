---
title: 'Læg jeres filer her, og skift'
purpose: 'Make switching so simple that a school does it alone: drop the files it already has, check what we found, press one button.'
description: >-
  One place to drop the school's old skema and lists. Phase 1 reads one Excel,
  CSV or PDF file with skemaer for all klasser into the preview that the Untis
  import already has, and creates missing klasser, fag, medarbejdere and
  lokaler. Phase 2 finds ringetider in the file and starts the setup wizard
  with it. Phase 3 takes the staff and student lists in the same drop, read
  without AI. Phase 0 watches two secretaries try today's import, and decides
  whether phases 2 and 3 are worth building.
status: 'Not started. Phases 0 and 1 can start now'
---

# Læg jeres filer her, og skift

## TL;DR

We'd rather schools switch on their own than have us do it (Niels, 2027-01-02), but they only will if it's super simple. Today Hanne sets up ringetider by hand, pastes each list into its own grid, and imports a skema klasse by klasse, unless the school uses Untis. The goal is **drop files → see what we found → Indlæs**.

Most of it exists. The [Untis import](100-whole-school-schedule-import.md) turns a file into a neutral `ImportedSchedule`, and everything after that (matching, **Opret**, preview, conflicts, apply) doesn't care which system the file came from. Phase 1 adds a second way to fill that model, using the AI reader from [25](25-schema-import.md).

## What Hanne meets today

| Step | Today | After this task |
|---|---|---|
| Ringetider | Typed in, before anything else | Suggested from the skema file, she confirms (phase 2) |
| Fag | Created one by one, or from an Untis file | Created from the skema file (phase 1) |
| Klasser, lokaler | A paste grid each, or from an Untis file | Created from the skema file (phase 1) |
| Skema, not Untis | One klasse at a time, in the skemabygger | One file for all klasser (phase 1) |
| Medarbejdere | Paste grid, or from an Untis file | Her own list, dropped with the rest (phase 3) |
| Elever & forældre | Paste grid | Her own list, dropped with the rest (phase 3) |

## Phase 0: watch two secretaries (Niels)

We don't know whether schools get stuck on the steps or never start. A simpler import only fixes the first.

- [ ] Ask two secretaries who don't know the product to sign up and get one klasse's skema in, with their own files. Sit next to them or share a screen. Don't help until they give up.
- [ ] Write down, without names or school data: where they stopped, what they asked, which files they had and in what format, and how long it took.
- [ ] Decide on phases 2 and 3 from that:
  - **Stuck on the steps** → build them, starting with the step that stopped them.
  - **Never got started, or had no usable files** → stop after phase 1. Free migration help ([56](56-free-migration-help.md)) is then the real answer, and the work is in how we offer it.

Phase 1 doesn't wait for this. It also saves us time when we do the move ourselves.

## Phase 1: one skema file for all klasser

**Importer data** → **Skema** takes Excel, CSV and PDF as well as the Untis files.

- **Reader.** A new service reads the file with `ScheduleFileReader` (and `ScheduleOcr` for scans), asks the model through `LlmClient`, and returns an `ImportedSchedule`. `ScheduleImportController.Read` picks it when the files aren't from Untis. Preview and apply stay as they are. Untis files never go through the model.
- **One call per klasse, not one for the whole file.** `LlmClient` caps an answer at 16,000 tokens, and 20 klasser with 30 lektioner each won't fit. Find the klasser first (sheet names, page headings, a klasse column), then read each one. Show progress ("Læser 3. klasse, 4 af 20").
- **Check that the right klasse came back.** In the eval for 25, the model returned another klasse's lektioner in about one of four runs when the klasse wasn't in the file. Have it return the klasse name as written, and leave out an answer that doesn't match.
- **Times.** `ScheduleRow` has a lesson number, because Untis files have no clock times. Match the file's times with `ScheduleMatcher.MatchLessons`. A time that fits no lektion is shown in the preview as left out, never moved to the nearest one.
- **No lesson number to recognise a lektion by.** `LessonKey` is null, so a second import matches on same fag, day and time. A moved lektion then counts as removed and added, and the existing warning about lost ugeplan and vikarer covers it. Good enough for a one-time move, and the help article should say so.
- **Failed klasser don't stop the rest.** List them with **Prøv igen**, and keep what was read.
- **Limits.** Today 10 MB, 60,000 characters and 3 scanned pages per file. Raise them for this flow after measuring memory and time. Scanned pages take about 5 seconds each, so 20 pages need progress and a cap.
- **Unknown file**: keep "Send os filen", and offer manual setup.
- **Same PR**: help articles `skema-importer.md` and `import.md`, the landing page card, the text on the site's switching page, and [FEATURES.md](../docs/FEATURES.md).

### Names of medarbejdere come first

The redaction from 25 only hides names the school has already registered. A school that drops its skema first has none, so every lærer's name would reach the model. The [databehandleraftale](../site/src/pages/databehandleraftale.astro) and [ai-data-boundary](../docs/adr/ai-data-boundary.md) say names are left out as far as possible.

So: **no medarbejdere yet → ask for the staff list before the file is sent to the model**, and say why in one sentence. Initials alone ("MHJ") are sent as they are, as in 25, and matched to the staff list on our side. A list in the file that explains the initials has full names, so it must be redacted too. Names of students follow the same rule as in 25: registered ones are removed. The page asks for a skema without student names.

This is the strict option, and it costs Hanne a step. See [Open](#open-niels).

## Phase 2: start with the file

- **Ringetider from the file.** When the school has none, suggest them from the lektion times in the file: start, end, lesson length and pauser. She sees them in the normal **Skoledag** form, filled in, and confirms. When the times don't fit one lesson length, fill in what we can and mark the rest. Times that differ per day wait for [105](105-time-slots-per-weekday.md).
- **The wizard's first question is the file.** Today step 1 is **Skoledag** and the import is offered in step 2. Turn it around: **Har I et skema i dag?** → **Læg det her** or **Nej, vi starter forfra**. The second is today's wizard, unchanged.
- Untis files have no times, so that path still asks for the school day.

## Phase 3: one drop for everything

- **One drop area for several files.** We say what each one is ("Skema, 12 klasser", "Medarbejdere, 27", "Elever, 214"), and she can correct it.
- **Lists of people never go to a language model.** Columns are recognised by their headings in code ("Navn", "E-mail", "Mor", "Klasse"). She fixes what we got wrong in the existing grids.
- **If we can't tell what a file is, it is treated as having children's data** and isn't sent to the model. She picks the type herself.
- CPR columns are dropped in the browser, before upload, with a note that we don't use them.
- **One summary, one button**: everything that will be created, grouped, with questions first. Order of saving: medarbejdere, lokaler and fag, klasser, elever & forældre, skemaer. If it stops, running it again continues and creates nothing twice.
- **No invitations are sent.** That stays a separate button.

## Out of scope

- Old messages, ugeplaner, fravær and files from the old system.
- Logging in to the old system to fetch data.
- Alternating weeks (see [100](100-whole-school-schedule-import.md)).
- The migration CLI ([57](57-migration-cli.md)), which is deferred. This task makes its phase 2 less likely to be needed.

## Done when

- [ ] One Excel file and one PDF with at least 10 made-up klasser each give the right skemaer for every klasse, in a school that only has its ringetider and medarbejdere.
- [ ] Every registered name, of medarbejdere and students, is gone from the text sent to the model. Tested at the HTTP boundary, as in 25.
- [ ] With no medarbejdere registered, nothing is sent to the model.
- [ ] With **Tillad AI-funktioner** off, Untis files still work and the others explain why they don't.
- [ ] A klasse that fails is listed, and the others can still be imported.
- [ ] Tenant isolation and admin-only are tested for every new endpoint.
- [ ] An e2e test drops a file, answers one question and sees the skema in the skemabygger.
- [ ] The AI cost of a 20-klasse school is measured and fits in the €3 a trial school has per month ([PRICING.md](../docs/PRICING.md#ai-use)). One klasse costs under €0.01 today.
- [ ] One of the secretaries from phase 0 gets her whole school's skema in without help.

## Open (Niels)

1. **Staff list before the skema?** Recommended: yes, as above. The alternative is to let lærere's names go to Scaleway for schools that have none registered. That saves a step, but weakens what the databehandleraftale says.
2. **Who are the two secretaries** for phase 0?

## Dependencies

- [25](25-schema-import.md): the production key.
- [94](94-hold-across-classes.md) first if possible. Lektioner that klasser share show as double bookings until then, and whole-school files are full of them.
