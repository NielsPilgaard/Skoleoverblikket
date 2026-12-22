---
title: 'Lokalt værktøj der bytter navne ud med uigennemsigtige id''er'
purpose: 'Scope a local-only CLI that pseudonymises school sample files (schemas, staff lists) so AI agents can help build importers and do migrations without seeing personal or school data.'
description: >-
  A .NET console tool in tools/pseudonymize that never touches the network.
  It swaps names, initials, contact details and the school's own details in
  CSV, Excel, PDF and scanned files for random opaque identifiers, consistent
  across one school's files, and keeps the key on the developer's machine
  outside any repo. Commands: init, names, scan, apply, verify, restore,
  forget. Reuses PiiRedactor and ScheduleFileReader. Needs an amendment to the
  AI data boundary ADR before its output may go to Claude.
status: 'Proposed'
---

# Lokalt pseudonymiseringsværktøj

## TL;DR

Migration ([56](56-free-migration-help.md), [57](57-migration-cli.md)) and new import formats ([100](100-whole-school-schedule-import.md)) start from a school's real files: schemas full of teacher names and initials, sometimes staff lists. AI agents (Claude, GitHub) would make that work fast, but [ai-data-boundary](../docs/adr/ai-data-boundary.md) keeps personal and school data out of their reach. Build a **local-only CLI** that replaces every name, initial, contact detail and school-identifying detail with **opaque identifiers**, keeps the key on our machine, checks the result, and can map the identifiers back in what the agent produces. The agent sees `Lærer-014` and `QXV`; we apply the result with the real names.

## Context

- `PiiRedactor` ([api/Skoleoverblikket.Api/Llm/PiiRedactor.cs](../api/Skoleoverblikket.Api/Llm/PiiRedactor.cs)) already does the hard text work for the EU language model: `Normalize` (ligatures, decomposed å, soft hyphens), `NameReplacer` (whole-word, longest first, capital-letter rule, names broken over lines), `MaskPatterns` (CPR, email, phone). It needs the school's name lists. Reuse it; don't write a second matcher.
- `ScheduleFileReader` turns .csv/.xlsx/.pdf into the text the importer sees; `ScheduleOcr` reads scanned PDFs with Tesseract. Reuse both so the tool sees a file exactly as an importer will.
- The school data export (`SchoolExportService`) is a ZIP with one CSV per table (`Staff.csv`, `Students.csv`, `Parents.csv` …): a ready-made name list once the school's people are in. Before that, the school's own staff list or a hand-typed list does the job.
- Pseudonymised data is still personal data in GDPR terms for whoever holds the key (art. 4(5), recital 26). Our ADR is stricter than GDPR anyway, so its change (D1) is a product decision, not a legal loophole.

## Decisions (before building)

- **D1 — Amend [ai-data-boundary](../docs/adr/ai-data-boundary.md).** Today only "fix specs and code" may cross to the public zone. Proposal: files that passed `verify` may also be given to an agent in a local session. Files committed to the public repo as test fixtures must also have room names, school name and any free text replaced (the tool's `--strict` mode), because a real school's layout can identify the school. Niels decides.
- **D2 — Identifier shape. Recommended: opaque but shaped.** People become `Lærer-014`, `Pædagog-003`, `Elev-0041`, `Forælder-0102` (role from the name list, so an agent can still tell teacher from aide). Initials keep their length and case (`NPG` → `QXV`), drawn at random and never equal to a real initial on the list, because import readers match initials by shape. School → `Skole-A`; addresses, emails and phones → masked by `MaskPatterns`. Klasse names, fag and time slots stay (not personal, and the reader needs them).
- **D3 — Random, not hashed.** Identifiers are random and stored in the key. A hash of a name can be reversed by trying every Danish name.

## Proposed scope

### Tool

`tools/pseudonymize/`, a .NET 10 console project that references the API project for `PiiRedactor`, `ScheduleFileReader` and `ScheduleOcr`. **No network code**: no `HttpClient`, no LLM client, nothing registered from the API's DI. A test fails if the tool's assembly references `System.Net.Http` use.

| Command | Does |
|---|---|
| `init <school>` | Creates the key store under `%LOCALAPPDATA%/Skoleoverblikket/pseudonym/<school>/`. Refuses any path inside a git work tree. |
| `names <school> --from <export.zip \| staff.csv \| ->` | Adds people (name, initials, role), the school's name, address, domain and optionally room names. |
| `scan <school> <files…>` | Lists likely names **not** on the list: capitalised words found in a bundled Danish first-name and surname list (Danmarks Statistik name statistics, check reuse terms) and 2–4-letter capital tokens where initials usually sit. The developer adds or ignores each. |
| `apply <school> <files…> --out <dir> [--strict]` | CSV and Excel: cells rewritten in place, layout and formatting kept (ClosedXML). PDF and scans: written as `.txt` from the same extraction the importer uses. Unresolved `scan` hits block it unless `--accept-remaining`. Writes a manifest with counts only, never real values. `--out` inside the repo is refused unless `--strict`. |
| `verify <school> <dir>` | Fails if any listed name, initial, school detail, CPR, email or phone survives. `apply` runs it automatically. |
| `restore <school> <file>` | Maps identifiers back in an agent's output (a migration.json for [57](57-migration-cli.md), a matching table), written next to it locally. |
| `forget <school>` | Deletes the key and the originals the manifest lists, after confirmation. Run when the reader ships or the migration is done. |

### Guard rails

- Key and originals never enter a repo: path check in `init`/`apply`, and a gitleaks rule for the key file's marker line.
- Same person, same identifier across all of one school's files and runs, so an agent can match a teacher across samples.
- Names broken across lines, odd spellings and "Hanne Jensen (HJ)" are all covered by `PiiRedactor`'s rules; add tests for each layout we meet.

### Tests

The tool's public interface is the CLI, so tests run it as a process on made-up files (CSV, Excel, text PDF, scanned PDF) and check the output and `verify`. No real school files in the repo, ever. Note in [TESTING.md](../docs/TESTING.md) that local tools are tested through their CLI.

### Docs

- A short `tools/pseudonymize/README.md`: the workflow (init → names → scan → apply → give the agent the output → restore → forget).
- [56](56-free-migration-help.md) and [100](100-whole-school-schedule-import.md) link to it from their process steps.

## Out of scope

- Re-rendering a pseudonymised PDF that looks like the original. Text output is what the importer reads anyway; revisit if a reader needs page coordinates.
- Any upload or sync. Files go in and out by hand.
- Use inside the API. The EU language model path keeps `RedactedText` as today.

## Open questions

- Is the Danmarks Statistik name list free to bundle in a public repo? If not, the `scan` step uses only the school's own lists plus the initials heuristic.
- Should `restore` refuse identifiers it doesn't know (agent invented `Lærer-099`)? Probably yes, listing them.
- Where do originals live while we work: only on the developer's encrypted disk, or in the EU bucket from [100](100-whole-school-schedule-import.md)?
