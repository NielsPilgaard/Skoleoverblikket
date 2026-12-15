---
title: 'Schema import via AI'
purpose: 'Let a school that switches to us upload its old schedule instead of typing it in again.'
description: >-
  Admin uploads a class's schedule (xlsx, csv, pdf) in the schema builder. The
  API extracts the text, redacts names, has the EU language model read it, and
  matches the answer to the school's fag, lærere, lokaler and lesson times. The
  lessons show as suggestions the admin adds. Also built the shared LlmClient.
status: 'Built, with OCR. Waiting for the production key and more real schedules'
---

# Task 25: Schema Import via AI

## Built so far / Next

**Built 2026-12-13** (branch `feat/25-schema-import`): the whole flow below, plus the shared LLM client (`Llm/`), usage table and monthly budgets from [task 46](feedback/46-feedback-ai-triage.md) scope 1.

**Next (Niels):**

1. Set `Llm_ApiKey` in Dokploy **before merging**: the landing page card and the setup wizard mention the import as soon as this deploys, but the button is hidden without a key. Use a new Scaleway key limited to Generative APIs, not the local test key.
2. Set the `migration-reviewed` label (`Add_LlmUsage`: one new table).
3. Try 2–4 more real schedules from other systems. The first one works.
4. Check the model's price on [Scaleway's price list](https://www.scaleway.com/en/pricing/model-as-a-service/). €0.60 / €1.80 per million tokens came from search results, because the page blocks automated reads.

**Model eval** (5 synthetic files: list CSV, merged Excel grid, Excel with a sheet per class, PDF grid, whole-school PDF with initials; 29 lessons each; correct = day, time, fag, lærer and lokale):

| Model | Result | Note |
|---|---|---|
| `deepseek-v4.1-flash-1017`, reasoning off | **435/435** | **Chosen.** 2–4 s, under €0.01 per import |
| `deepseek-v4.1-flash-1017`, reasoning on | 580/580 over 4 runs | 7–27 s, once 51 s in the app |
| `glm-5.3` | 426/435 | Up to 58 s. All 9 misses come from the reader bug |
| `deepseek-v4-flash-0731` | All correct, or nothing | 3 of 15 answers hit the 16k output limit and were useless |
| `qwen3.6-35b-a3b` | 425/435 | Same course wrong every time, up to 43 s |
| `gpt-oss-120b` | 397/435 | Cheapest, but wrong rooms and teachers at random |
| `mistral-small-3.2-24b` | 417/435 | Leaves out lessons |

The other models ran with reasoning on. Only the chosen model was rerun after a fix to how text under a PDF grid is read (3 lessons per run in the whole-school PDF). GLM 5.3 Flash isn't offered by Scaleway.

### Test with a real schedule and problem files (2026-12-14)

One real schedule (ForældreIntra, saved with "Microsoft Print to PDF"), about 35 made-up files with one problem each, and the 5 files from the eval above. All went through the real endpoint and the chosen model.

| Files | Before | After |
|---|---|---|
| The real schedule | Refused, no text | **30/30 lessons** |
| The same page as a PDF with text | 18/30 | **30/30** |
| Scans: skewed up to 3°, sideways, upside down, 100 dpi, noisy, black lines, dark header, two weeks | Refused | **All lessons** |
| The 5 eval files | 145/145 | 145/145, and 58/58 for the two PDFs as scans |

**OCR** (`ScheduleOcr`): Microsoft Print to PDF draws the letters as shapes and pictures, so the PDF has no text. When a PDF's text doesn't name at least three weekdays, the API runs pdftoppm and Tesseract (Danish) on it. Both are installed in the API image. The picture never leaves the server, and the words go through the same grid reader and redaction as a PDF with text. Limits: 3 pages, one file at a time, 30 seconds. About 5 seconds per page with the model. A scan where no weekdays can be read is refused, because the days would be guesses.

**Other fixes from the test:**

- Notes like "KH er vikar for AM" gave the lesson to the substitute. The prompt now says to ignore them.
- Text above a time that is centered in its row ended up in the lesson before. Rows are now split by the drawn table lines, or else by the widest gap.
- UTF-16 CSV and PDF text on its side let registered names past the redaction. So did names with "ﬁ" as one sign, a separate ring over the å or an invisible hyphen.
- Hidden Excel sheets, rows and columns were read.
- Lessons in PDFs lost their weekday when the header was "M T O T F", had a misread day, or the schedule ran over two pages.
- A lesson that is the same in several weeks was suggested once per week.

**Known limits:**

- A name that Tesseract misreads isn't recognized, so it reaches the model like any name that isn't registered.
- A schedule for another klasse is usually refused, but in about one in four runs the model returned its lessons anyway.
- A PDF with the weekdays as rows loses its columns where cells are empty, and lessons get wrong times.
- A file with only start times fills one lesson, not two, for a double lesson.
- Pictures (.png, .jpg) and pictures inside Excel aren't read.

**Choices made that differ from the spec below:**

- **Names are redacted.** The spec sent the staff list to the model. Instead registered staff become codes ("Medarbejder-3"), registered students, CPR, phone and email are removed, and names are matched locally. A name that isn't registered does reach the model.
- **`.xls` isn't supported.** ClosedXML can't read it. The message says to save as .xlsx.
- **Unclear names are never guessed.** Two possible matches give none, and lærer names get no typo matching (Line/Lise Madsen). The admin picks once per name, and it applies to every lesson with it.
- **"Tilføj alle" skips lessons that would replace an existing one.** Those are added one at a time.
- **Response** has only `slots`; the unresolved name lists are derived from it in the browser.
- **Limits:** 60,000 characters per file. AI budget per school per month: €10 when paying, €3 on trial or free access, with a link to Abonnement when it is used (decided by Niels 2026-12-13, see [PRICING.md](../docs/PRICING.md#ai-use)).
- **AI switch:** **Tillad AI-funktioner** on Skoleindstillinger (`School.AllowAiFeatures`, on by default), the one switch for every AI feature ([90](90-in-app-assistant.md) D11). `LlmClient` refuses the call when it is off, so no feature can forget the check. The import button is hidden and the endpoint answers 403.
- **Onboarding:** a note in the setup wizard and a prompt on an empty schema. No separate dashboard step.

## Context

Schools switching to Skoleoverblikket have existing schedules in other tools — exported as Excel, CSV, or PDF. Manually re-entering every slot is a barrier to adoption. This feature lets admins upload their current schedule file and get slot suggestions back — same ghost-slot UX as task 21 (accept individually or all at once).

**No FastAPI sidecar.** Pure .NET: extract text from file, send to the EU LLM (Scaleway Generative APIs, [ai-data-boundary](../docs/adr/ai-data-boundary.md)), parse structured response. Same AI setup as task 21.

**Model**: start with GLM 5.3 Flash where Scaleway lists it, otherwise `glm-5.3`; test `deepseek-v4.1-flash` against it on 3–5 real schedule exports (CSV, Excel, PDF) and keep the cheapest that resolves names correctly. Set it in `Llm__Models__SchemaImport`. `glm-5.3` caps output at 16k tokens on Serverless (DeepSeek: 32k), enough for one class's week.

---

## Supported input formats

| Format | Extraction library | Notes |
|--------|--------------------|-------|
| CSV | Built-in (`StreamReader`) | Raw text → LLM |
| Excel (.xlsx / .xls) | **ClosedXML** (already in csproj) | Read cells as text table → LLM |
| PDF | **PdfPig** (add to csproj, Apache 2.0) | Extract text per page → LLM |

Scanned PDFs are read with Tesseract in the API. Image files are not supported. The model takes images, but a picture can't be redacted.

---

## .NET Changes

### New NuGet

```xml
<PackageReference Include="UglyToad.PdfPig" Version="..." />
```

Only addition needed. ClosedXML already present.

### New files

- `Services/SchemaImportService.cs` — text extraction per format + LLM call + fuzzy-match
- `Services/SchemaImportTextExtractor.cs` — per-format extraction logic (CSV, Excel, PDF)

### Modified files

- `Controllers/SchemasController.cs` — add `POST .../import` endpoint
- `Services/ServicesExtensions.cs` — register `SchemaImportService`
- `appsettings.json` — shared `Llm` section ([task 46](feedback/46-feedback-ai-triage.md) scope 1); built here if this task lands first
- `Skoleoverblikket.Api.csproj` — add PdfPig

### New endpoint

```
POST /api/v1/classes/{classId}/schemas/{schemaId}/import
Content-Type: multipart/form-data
Body: file (csv/xlsx/xls/pdf, max 10 MB)
```

Response:
```csharp
record SchemaImportSuggestionResponse(
    IReadOnlyList<ImportedSlotSuggestion> Slots,
    IReadOnlyList<string> UnresolvedCourseNames,
    IReadOnlyList<string> UnresolvedTeacherNames,
    IReadOnlyList<string> UnresolvedRoomNames
);

record ImportedSlotSuggestion(
    Guid? TimeSlotId,       // null = no matching timeslot found
    DayOfWeek Weekday,
    Guid? CourseId,
    string CourseName,      // raw name from import (for unresolved display)
    Guid? TeacherId,
    string TeacherName,
    Guid? RoomId,
    string? RoomName
);
```

---

## Service flow (`SchemaImportService`)

1. Extract text from uploaded file (`SchemaImportTextExtractor`)
2. Load tenant context: courses, staff, rooms, timeslots for this schema
3. Build LLM prompt:
   - Extracted text
   - Known entity names as hints
   - Instruction to output structured JSON (`ImportedSlotSuggestion[]` shape)
4. Call the LLM via `IChatClient` (same setup as task 21, `GetResponseAsync<T>`)
5. Fuzzy-match LLM-returned names to entity IDs
6. Return `SchemaImportSuggestionResponse`

### Text extraction per format

```csharp
// CSV
using var reader = new StreamReader(stream);
return await reader.ReadToEndAsync();

// Excel (ClosedXML — already referenced)
using var workbook = new XLWorkbook(stream);
// iterate sheets → rows → cells → build text table

// PDF (PdfPig)
using var doc = PdfDocument.Open(stream);
// concat text from all pages
```

### Fuzzy matching

Normalize: lowercase, trim, strip punctuation. Then:
1. Exact match
2. Contains match  
3. Levenshtein ≤ 2 (implement inline, ~15 lines, no new NuGet)

---

## LLM prompt strategy

Send extracted text + context:

```
Du er en assistent der udtrækker skemainformation fra tekst.

Eksisterende fag: [liste]
Eksisterende lærere: [liste]  
Eksisterende lokaler: [liste]
Eksisterende tidspunkter: [liste med labels]

Udtræk alle skemaposter fra denne tekst og returner JSON:
[{ weekday: 0-6, timeslot_label: "...", course_name: "...", teacher_name: "...", room_name: "..." }]

Brug navne fra de eksisterende lister hvis muligt. Tekst:
[extracted text]
```

Use `Microsoft.Extensions.AI` `GetResponseAsync<ImportedSlotDto[]>` for typed output (same as task 21 pattern).

---

## Frontend

**New**: `SchemaImportModal.tsx`  
**Modified**: `SchemaBuilderPage.tsx` — add "Importer skema" button (admin only)

Flow:
1. "Importer skema" button opens modal
2. File picker — accepts `.csv,.xlsx,.xls,.pdf`
3. Upload via `POST /import` (multipart, no presign needed — file goes directly to API, not S3)
4. Loading state ~5–15 s: spinner + "Læser skema..."
5. Ghost slots rendered same as task 21 suggestions
6. Amber warning banner listing unresolved names
7. Accept individually or "Anvend alle" → calls existing `PUT .../slots`

**No S3 presign needed** — file goes directly to the API endpoint, processed in memory, discarded. No persistence required.

Use generated typed API client after spec updates.

---

## Task 21 dependency

Task 21 and task 25 share:
- Same LLM `IChatClient` config
- Same ghost-slot frontend component (task 21 defines it, task 25 reuses)

If task 21 not yet implemented when this is built, we need to add the AI client setup as part of this task.

---

## Aspire / infrastructure

No changes — no new services, no new containers.

---

## Verification

1. Upload a simple CSV with schedule data → endpoint returns correct slots
2. Upload an Excel file → same
3. Upload a PDF with text → same
4. Unresolved names appear in response + displayed in frontend banner
5. Accept all → slots appear in schema grid
6. `/verify` passes
7. `/test` Playwright: upload → review ghost slots → accept all

---

## Onboarding integration

This is a distinct import branch from the entity import wizard (`ImportPage.tsx` — students/parents, staff, rooms, board members via paste-grid) and from STIL import (task 23 — students/staff/classes/parents via SkoleGrunddata). Those three cover *who/where* (entities); this task covers *when* (the actual weekly schema/slots) — a school can complete every onboarding step (classes, rooms, staff) and still face a blank schema grid per class.

- Onboarding must point schools with an existing paper/Excel/PDF schedule at **this** import, not at the entity import wizard — they solve different problems and neither substitutes for the other. Copy in the setup wizard fork (see `SchoolSetupWizardPage.tsx`) must not conflate "import your data" (entities) with "import your existing schedule" (this task) — offer both as separate, clearly-labeled choices once this ships.
- After entity onboarding completes (classes/rooms/staff all created, via any of the three entity paths), the dashboard/onboarding flow should ask, per class: "Har du et eksisterende skema for denne klasse?" → this import. If no → task 21's AI suggestion. If neither → empty grid, manual entry.
- Until this task ships, the setup wizard's import fork only covers entities — do not reference schema import from the wizard yet.
