---
title: 'Lokalt værktøj der bytter navne ud med uigennemsigtige id''er'
purpose: 'Scope a local-only CLI that pseudonymises school sample files (schemas, staff lists) so a Scaleway model can help build importers and do migrations without seeing names or school details.'
description: >-
  A .NET console tool in api/tools/Skoleoverblikket.Pseudonymize that never touches the network.
  It swaps names, initials, contact details and the school's own details in
  CSV, Excel, PDF and scanned files for random opaque identifiers, consistent
  across one school's files, and keeps the key on the developer's machine
  outside any repo. Commands: init, names, scan, apply, verify, restore,
  forget. Reuses PiiRedactor and ScheduleFileReader. The AI data boundary ADR
  (decision 8) allows its verified output to go to a Scaleway model only.
status: 'Completed'
---

# Lokalt pseudonymiseringsværktøj

## TL;DR

Migration ([56](../56-free-migration-help.md), [57](../57-migration-cli.md)) and new import formats ([100](../100-whole-school-schedule-import.md)) start from a school's real files: schemas full of teacher names and initials, sometimes staff lists. An AI model would make that work fast. [ai-data-boundary](../../docs/adr/ai-data-boundary.md) lets only Scaleway (EU) see the samples, never Claude or GitHub, and only pseudonymised. Build a **local-only CLI** that replaces every name, initial, contact detail and school-identifying detail with **opaque identifiers**, keeps the key on our machine, checks the result, and can map the identifiers back in what the agent produces. The model sees `Lærer-014` and `QXV`; we apply the result with the real names.

## Built (2026-12-24, branch `feat/102-local-pseudonymizer`)

All seven commands, in [api/tools/Skoleoverblikket.Pseudonymize](../../api/tools/Skoleoverblikket.Pseudonymize/README.md). The README has the workflow. Covered by `PseudonymizeTests`, which runs the tool as a process on made-up files. D2 and D3 are built as recommended.

Choices made while building:

- **Folder**: `api/tools/`, next to the load seed tool, not a new `tools/`.
- **No list of Danish names.** `scan` asks about every word with a capital letter that isn't on a short list of schedule words. A list from Danmarks Statistik would miss rare and foreign names, which identify a person best, and its reuse terms no longer matter. The price is a few more words to ignore per school, and that a name without a capital letter isn't found unless it's in the key.
- **Too much rather than too little**: names and initials are replaced in any case, so a month or a fag code can go along. Inside a word they are found after a capital letter (`skemaHanne`) or next to a schedule word (`skemahanne`), but not in any other lower-case word, because Bo is also in "bord". What it can't find is in the README, and is why the output must be read through by hand.
- **The workbook is built anew** with values, formatting and layout, instead of changing the original. Comments, pictures, links, headers, validation lists and properties are left out, formulas become their results, and `verify` fails on any of them.
- **Output files are called `fil-01`…**, because a file name can hold a name. The tool prints which is which.
- **A name two people share** (Jensen) becomes `Navn-023`, since it can't stand for one of them. First name and surname in separate columns can therefore get two identifiers.
- **Street addresses** are masked too, which `MaskPatterns` doesn't do.
- **`restore` refuses unknown identifiers** and lists them.
- **`forget` skips a file that has changed** since it was read, in case another school's file has the same path now.

Not in the spec, added: the tool refuses to run inside Claude Code (`CLAUDECODE`), because it prints real names and an agent reads what its commands print.

Originals stay on the developer's encrypted disk while we work. An EU bucket for them is up to [100](../100-whole-school-schedule-import.md).

## Context

- `PiiRedactor` ([api/Skoleoverblikket.Api/Llm/PiiRedactor.cs](../../api/Skoleoverblikket.Api/Llm/PiiRedactor.cs)) already does the hard text work for the EU language model: `Normalize` (ligatures, decomposed å, soft hyphens), `NameReplacer` (whole-word, longest first, capital-letter rule, names broken over lines), `MaskPatterns` (CPR, email, phone). It needs the school's name lists. Reuse it; don't write a second matcher.
- `ScheduleFileReader` turns .csv/.xlsx/.pdf into the text the importer sees; `ScheduleOcr` reads scanned PDFs with Tesseract. Reuse both so the tool sees a file exactly as an importer will.
- The school data export (`SchoolExportService`) is a ZIP with one CSV per table (`Staff.csv`, `Students.csv`, `Parents.csv` …): a ready-made name list once the school's people are in. Before that, the school's own staff list or a hand-typed list does the job.
- Pseudonymised data is still personal data in GDPR terms for whoever holds the key (art. 4(5), recital 26). So the output stays in the EU zone (Scaleway, already a sub-processor); pseudonymising is data minimisation on top.

## Decisions (before building)

- **D1 — Decided 2026-12-22.** [ai-data-boundary](../../docs/adr/ai-data-boundary.md) decision 8: files that passed `verify` may be given to a Scaleway model in a local session, for a school with AI features on. Never to Claude or GitHub. Test fixtures in the public repo are made up by hand, never this tool's output.
- **D2 — Identifier shape. Recommended: opaque but shaped.** People become `Lærer-014`, `Pædagog-003`, `Elev-0041`, `Forælder-0102` (role from the name list, so an agent can still tell teacher from aide). Initials keep their length and case (`NPG` → `QXV`), drawn at random and never equal to a real initial on the list, because import readers match initials by shape. School → `Skole-A`. Each staff email gets its own opaque address (`laerer-014@skole-a.invalid`), stored in the key, so `restore` gives back the real one and [57](../57-migration-cli.md) can still match staff by email. Other emails, addresses and phones → masked by `MaskPatterns`. Klasse names, fag and time slots stay (not personal, and the reader needs them).
- **D3 — Random, not hashed.** Identifiers are random and stored in the key. A hash of a name can be reversed by trying every Danish name.

## Proposed scope

### Tool

`tools/pseudonymize/`, a .NET 10 console project that references the API project for `PiiRedactor`, `ScheduleFileReader` and `ScheduleOcr`. **No network code**: no `HttpClient`, no LLM client, nothing registered from the API's DI. A test fails if the tool's assembly references `System.Net.Http` use.

| Command | Does |
|---|---|
| `init <school>` | Creates the key store under `%LOCALAPPDATA%/Skoleoverblikket/pseudonym/<school>/`. Refuses any path inside a git work tree. |
| `names <school> --from <export.zip \| staff.csv \| ->` | Adds people (name, initials, role), the school's name, address, domain and optionally room names. |
| `scan <school> <files…>` | Lists likely names **not** on the list: capitalised words found in a bundled Danish first-name and surname list (Danmarks Statistik name statistics, check reuse terms) and 2–4-letter capital tokens where initials usually sit. The developer adds or ignores each. |
| `apply <school> <files…> --out <dir>` | CSV and Excel: cells rewritten in place, layout and formatting kept (ClosedXML). PDF and scans: written as `.txt` from the same extraction the importer uses. Unresolved `scan` hits block it unless `--accept-remaining`. Writes a manifest with counts only, never real values, next to the output; the originals' paths go in the key store. `--out` inside a git work tree is refused. |
| `verify <school> <dir>` | Fails if any listed name, initial, school detail, CPR, email or phone survives anywhere in the output file, not just in the importer's view: every sheet (hidden too), hidden rows and columns, comments, sheet names, headers and document properties, with no text limit. `apply` runs it automatically. |
| `restore <school> <file>` | Maps identifiers back in an agent's output (a migration.json for [57](../57-migration-cli.md), a matching table), written next to it locally. |
| `forget <school>` | Deletes the key and the originals whose paths the key store holds, after confirmation. Run when the reader ships or the migration is done. |

### Guard rails

- Key and originals never enter a repo: path check in `init`/`apply`, and a gitleaks rule for the key file's marker line.
- `apply` rewrites the whole workbook, not only what `ScheduleFileReader` reads: hidden sheets, rows, columns, comments and document properties are rewritten or dropped, so what `verify` checks is the file the agent gets.
- Same person, same identifier across all of one school's files and runs, so an agent can match a teacher across samples.
- Names broken across lines, odd spellings and "Hanne Jensen (HJ)" are all covered by `PiiRedactor`'s rules; add tests for each layout we meet.

### Tests

The tool's public interface is the CLI, so tests run it as a process on made-up files (CSV, Excel, text PDF, scanned PDF) and check the output and `verify`. No real school files in the repo, ever. Note in [TESTING.md](../../docs/TESTING.md) that local tools are tested through their CLI.

### Docs

- A short `tools/pseudonymize/README.md`: the workflow (init → names → scan → apply → give the output to the Scaleway model → restore → forget).
- [56](../56-free-migration-help.md) and [100](../100-whole-school-schedule-import.md) link to it from their process steps.

## Out of scope

- Re-rendering a pseudonymised PDF that looks like the original. Text output is what the importer reads anyway; revisit if a reader needs page coordinates.
- Any upload or sync. Files go in and out by hand.
- Use inside the API. The EU language model path keeps `RedactedText` as today.
