---
title: 'AI suggestions for lesson content and lektier in the ugeplan'
purpose: 'Spec for a one-click "Foreslå indhold" button in the ugeplan edit modal that drafts the next lesson''s description and lektier from the class''s recent ugeplan history.'
description: >-
  Adds a "Foreslå indhold" button to the ugeplan EditSlotModal. One click sends
  the class's recent lessons in the same course (about 12 lessons with content,
  at most 6 weeks back) plus the week notes, redacted for names, to the EU LLM
  (Scaleway) and fills Beskrivelse and Lektier as an editable draft. Button
  only, no chat. Included in Basis, school-level switch default on, 30 calls per
  user per day, the school's monthly AI budget. Suggestion text is never stored.
status: 'Built 2026-12-15 (branch feat/66-ai-weekplan-suggestions). Waiting for the migration label and the production key'
---

# AI suggestions for lesson content and lektier in the ugeplan

## TL;DR

In the ugeplan edit modal, a teacher clicks **Foreslå indhold**. The API collects this class's most recent lessons in the same course (up to ~12 lessons with content, max 6 weeks back), the week notes for those weeks and the target week, replaces student and staff names with placeholders, and asks the EU LLM ([ai-data-boundary](../docs/adr/ai-data-boundary.md)) for the natural next lesson. The answer fills Beskrivelse and/or Lektier as an unsaved draft; the teacher edits and presses Gem as usual. **Nyt forslag** regenerates. No chat, no free-text prompt. Included in Basis, admin can turn it off per school, 30 calls per user per day, shared monthly LLM budget. Only usage counts are stored, never the prompt or the suggestion.

## Built so far / Next

Built 2026-12-15 on `feat/66-ai-weekplan-suggestions`:

- `WeekPlanSuggestionService` and `POST /api/v1/classes/{classId}/week-plan/suggestions`, authorized with `EditWeekPlan`. `WeekPlanDto.CanSuggest` shows the button to staff when the model is set up and the school allows AI.
- `LlmUsage.UserId` (Keycloak subject) and migration `Add_LlmUsage_UserId`. `LlmClient.CompleteAsync` takes a user id and a temperature, and `CallsTodayAsync` counts a person's calls since Danish midnight.
- **Foreslå indhold** / **Nyt forslag** in `LessonEditor`, with the disclosure line, the cold-start hint and the error text.
- `WeekPlanSuggestionTests` (16 tests) and one e2e test in `weekplan-lesson-editor.spec.ts` with the endpoint stubbed, like skemaimport's.
- Eval (D12), below. `Llm:Models:WeekPlanSuggestion` is `deepseek-v4.1-flash-1017`.

Choices made while building:

- **Feature key** is `WeekPlanSuggestion`, not `weekplan-suggest`: `LlmUsage.Feature` is the same key as `Llm:Models`, and skemaimport uses `SchemaImport`.
- **Names in lowercase are removed too** (D4). The shared `PiiRedactor` only removes a single-word name that starts with a capital letter, so skemaimport keeps "maj". Ugeplan text is typed by hand, so this feature passes `anyCase: true`: "lukas" goes, and so does the month "maj" when a pupil is called Maj, as D4 accepts. The test list's "'maj' lowercase survives" holds only when no pupil has that name.
- **Staff first names** (3+ letters) become `[lærer]` too, not only full names: ugeplaner say "Mette".
- **Autosave**: the editor has no Gem button. A suggestion goes into the fields and saves like typed text, and "Fortryd mine ændringer" brings back what was there. So the D11 line reads "Læs det igennem: det gemmes som din egen tekst." instead of "før du gemmer".
- **Nyt forslag** sends what the fields held before the first suggestion, plus the last suggestion, at temperature 0.9 (first suggestion 0.3). It asks "Erstat det du har skrevet?" only if the teacher changed the suggestion since.
- **Both fields filled**: the confirmed replace sends neither field's text, as both get replaced.
- Each history field and week note is cut at 1,500 characters to keep the prompt small. A retry after invalid JSON counts toward the 30 a day.
- The sub-processor list (`dataProcessing.ts`) already names "forslag i ugeplanen", so no notice is needed.
- Status codes: day limit and paid budget 429, free budget 402 (asks the teacher to contact the office), AI off 403, not configured or failed 503.

Next (Niels): set the `migration-reviewed` label, merge, and try it on a real class once `Llm_ApiKey` is in Dokploy.

### Eval (D12), 2026-12-15

Ten synthetic histories (dansk 2. and 8., matematik 5. and 9. with a påske gap, engelsk 4. and 7. with a given Beskrivelse, natur/teknologi 3., idræt 1. without lektier, cold start in historie 6. and in musik with no klassetrin), the service's prompt, JSON schema output, no reasoning. "GLM 5.3 Flash" isn't listed on Scaleway; `mistral-small-3.2` was added as a cheap extra.

| Model | Valid JSON first try | Time | Tokens in/out | Verdict |
|---|---|---|---|---|
| `deepseek-v4.1-flash-1017` | 10/10 | ~1.2 s | ~480/143 | Picked. Same shape every time (goal + 3-4 bullets), sensible next step (sk → sk/st, brøker → forskellige nævnere, page numbers carry on), lektier left empty where the history had none. ~€0.0005 a call, ~€0.0012 with a full 12-lesson history. |
| `glm-5.3` | 10/10 | ~1.3 s | ~480/118 | Good Danish and progression, but invents book pages on a cold start ("grundbogen s. 4-7") and drifts from the format. |
| `mistral-small-3.2` | 10/10 | ~1.0 s | ~480/100 | Weaker Danish ("slutttet", "smide bolden"), vaguer goals. |

## Why

- Thomas (teacher) fills in the ugeplan every week for every course. Most of that is "what comes after last week": the next step in a topic and homework that fits. A good draft in one click saves minutes per lesson, every week, for every teacher. This is daily value, unlike [25](25-schema-import.md) (onboarding) and [21](21-ai-suggestions-for-schema.md) (once a year).
- Button, not chat: Hanne and Thomas shouldn't have to learn to prompt. The input is data we already have.

## Context

- Lesson content already exists: `WeekPlanSlot.Description` and `WeekPlanSlot.Lektier` (Markdown, 8000 chars each), per `SchemaSlot` per ISO week. `WeekPlan.Notes` is the class-wide note for the week. Course is `WeekPlanSlot.OverrideCourseId` if set, else `SchemaSlot.Course`. Klassetrin is `Class.GradeLevel` (nullable).
- Editing happens in `EditSlotModal` ([WeekPlanPage.tsx](../web/src/pages/WeekPlanPage.tsx)), which keeps a local autosave draft. Writes are authorized by the `EditWeekPlan` policy ([AUTHORIZATION.md](../docs/AUTHORIZATION.md#week-plan-writes-editweekplan)).
- `WeekPlanController` is a legacy controller that writes `AppDbContext` directly; `WeekPlanService` exists. The new endpoint goes through a new service (below), per AGENTS.md.
- The shared LLM client (`ILlmClient`, `Llm__*` config, `LlmUsage` table, monthly budgets) is specified in [46](feedback/46-feedback-ai-triage.md) and may be built first by [25](25-schema-import.md). **25 built it** as `LlmClient` (tests stub `IChatClient`), with `PiiRedactor`. `LlmUsage.TenantId` is required and there is no `UserId` yet: add it here for the per-user cap. Usage rows are already deleted after 90 days. The 25 eval found that models asked for a weekday number often count from 0, so ask for names.
- Scaleway is on the sub-processor list for email and AI today (`web/src/content/dataProcessing.ts`, names ugeplan suggestions), but task [89](89-dpa-v1-2.md) takes purposes off the list until they run. Before launch, check that the list names ugeplan suggestions; if not, add the purpose and give schools notice first.

## Decisions

- **D1 — Unit**: one lesson per click, from inside `EditSlotModal`. No week-level "fill everything" button.
- **D2 — History**: same class, same effective course. The most recent lessons *with content* (Beskrivelse or Lektier non-empty) before the target lesson, including earlier lessons in the same week. Cap at 12 lessons or 6 ISO weeks back, whichever comes first. Counting lessons instead of calendar weeks means holidays don't leave an empty history. Each lesson is sent as date, weekday, Beskrivelse, Lektier. Parallel classes (4.a/4.b) are **not** used.
- **D3 — Week notes**: `WeekPlan.Notes` for every week the history touches, plus the target week's notes. File contents are not sent; file names at most.
- **D4 — Redaction**: deterministic, in the API, before the call. Student names of the class (first name, full name, first name + last initial) → `[elev]`; staff names in the tenant → `[lærer]`; CPR, phone, email by regex. Whole-word, case-insensitive matches, as in [45](feedback/45-feedback-capture.md), so a lowercase "lukas" is caught too. Over-redacting "maj" the month for a student called Maj is accepted. Build as a shared `PiiRedactor` service if 46 hasn't, and reuse it there. The prompt also says "nævn aldrig elever ved navn".
- **D5 — Access and cost**:
  - Included in Basis, not a module.
  - School setting **"Tillad AI-funktioner"** on `School` (`AllowAiFeatures`, default `true`), one switch for every AI feature ([90](90-in-app-assistant.md) D11), toggled by an admin on the school settings page. Off → button hidden, API returns 403 ProblemDetails.
  - Anyone who passes `EditWeekPlan` for the slot may use it. No new role.
  - 30 calls per user per day → 429 ProblemDetails "Du har brugt dagens AI-forslag. Prøv igen i morgen."
  - The school's monthly AI budget ([PRICING.md](../docs/PRICING.md#ai-use), built in 25). `LlmStatus.BudgetExceeded` → 429, `FreeBudgetExceeded` → 402. Same wording as skemaimport, but a teacher can't open Abonnement: ask them to contact the office instead of linking.
  - LLM not configured (`Llm__BaseUrl`/`ApiKey` unset) → button hidden (expose via the existing settings or a small capability flag on the week plan response).
- **D6 — Cold start**: fewer than 2 earlier lessons with content → still generate from course + klassetrin + date. Response carries `limitedHistory: true`; the modal shows a grey line "Få tidligere lektioner at bygge på — forslaget er generelt."
- **D7 — Fill rules** (steering without typing), based on what is in the modal fields *now* (the draft, not the saved value):
  - Both empty → suggest both.
  - Beskrivelse filled, Lektier empty → keep Beskrivelse verbatim as given, suggest Lektier that fits it.
  - Lektier filled, Beskrivelse empty → suggest Beskrivelse only.
  - Both filled → confirm "Erstat det du har skrevet?" then suggest both.
  - The current field text is redacted like the history before sending.
- **D8 — Regenerate**: after a suggestion, the button reads **Nyt forslag**. It sends the same input plus the previous suggestion with "giv et andet bud", at a higher temperature. No free text, no chips ("kortere", "differentieret") in v1.
- **D9 — Output**: model returns JSON `{ "beskrivelse": string, "lektier": string }`. One retry on invalid JSON, then ProblemDetails "Kunne ikke lave et forslag, prøv igen." Short Markdown: Beskrivelse ≤ ~5 lines (goal + 2–4 activities), Lektier ≤ ~2 lines, hard-truncated at 8000. Lektier may be empty; if the history has no lektier for this course, don't invent any. Ask for the natural next step at the klassetrin level; don't cite specific Fælles Mål (hallucination risk). Danish, teacher tone, no `[elev]`/`[lærer]` in the output (strip if present).
- **D10 — Storage**: the suggestion is never stored server-side; it goes straight into the modal draft and becomes the teacher's own text when saved. Each call writes one `LlmUsage` row (46's table, `Feature = "weekplan-suggest"`, plus nullable `UserId` and `TenantId` for the per-user cap), no prompt or response. Delete `LlmUsage` rows older than 90 days.
- **D11 — Transparency**: no "AI-genereret" label towards parents; the teacher reviewed and owns the text. Under the button, small grey text: "Forslaget laves af AI ud fra klassens seneste ugeplaner. Læs det igennem, før du gemmer." The sub-processor list covers the processing once it names the purpose (see above).
- **D12 — Model**: eval like 25/46 before go-live. Ten synthetic ugeplan histories (dansk, matematik, engelsk, natur/teknik; indskoling to udskoling; one with a holiday gap; one cold start) through GLM 5.3 Flash (if listed), `glm-5.3` and `deepseek-v4.1-flash`. Judge Danish quality, sensible progression, valid JSON first try, cost per call. Cheapest good-enough model goes in `Llm__Models__WeekPlanSuggestion`. Synthetic data only; no real school data in the repo.

## Scope

### API

- `Services/WeekPlanSuggestionService.cs` (sealed, primary constructor: `AppDbContext`, `ITenantContext`, `ILlmClient`, `PiiRedactor`, `TimeProvider`). One public method `SuggestAsync(classId, request, userId, ct)` returning a small result enum + DTO (`Ok`, `NotFound`, `Disabled`, `DailyLimit`, `BudgetExceeded`, `LlmFailed`). Loads history with `AsNoTracking` projections, redacts, builds the prompt, calls the LLM, validates JSON, writes `LlmUsage`, saves once.
- Endpoint on `WeekPlanController`:

  ```
  POST /api/v1/classes/{classId}/week-plan/suggestions
  Body: { isoYear, isoWeek, schemaSlotId, currentDescription?, currentLektier?, previousSuggestion? }
  200: { description: string | null, lektier: string | null, limitedHistory: bool }
  ```

  Authorized with `EditWeekPlan` on `(classId, schemaSlotId)`, same as the slot PUT. `description`/`lektier` is `null` for a field the fill rule (D7) left alone. The controller only maps the enum to status codes.
- `School.AllowAiFeatures` (bool, default true) + migration via `/add-migration`. Expose it in `SchoolSettingsDto` / `UpdateSchoolSettingsRequest`. `SchoolsController.UpdateSettings` writes `AppDbContext` directly; since this changes its logic, move settings read/write into a `SchoolSettingsService` in the same PR.
- `PiiRedactor` and `ILlmClient`/`LlmUsage`/budget if not yet built (see [46](feedback/46-feedback-ai-triage.md) for their spec). Register in `AddDomainServices`.
- `LlmUsage` gets nullable `UserId` + `TenantId` columns if 46 built it without them. Per-user cap counts rows for `(UserId, Feature, today in Europe/Copenhagen)`.
- Prompt template as a constant in the service. System prompt in Danish, includes course name, klassetrin (or "ukendt"), target date and weekday, fill mode, and the rules from D9.
- `appsettings.json`: `Llm__Models__WeekPlanSuggestion`. Note in [DEPLOYMENT.md](../docs/DEPLOYMENT.md) alongside the other `Llm__*` keys.

### Web

- `EditSlotModal`: **Foreslå indhold** button (sparkle icon + text, `data-testid="weekplan-suggest"`) between the fields and Gem, shown when the school setting is on and the LLM is configured. Loading state "Laver forslag…" disables the button and both fields. Result fills the fields per D7 and flows into the existing autosave draft. Then the button reads **Nyt forslag**. Errors show the ProblemDetails `detail` inline under the button.
- Confirm dialog for D7 "both filled" (use the existing confirm pattern).
- Grey disclosure line (D11) and `limitedHistory` hint (D6).
- Phone: the modal already works on mobile; check the button doesn't push Gem off-screen at 375px.
- School settings page: checkbox "Tillad AI-funktioner" with one line of help text.
- Landing page: update the ugeplan card in `web/src/content/features.tsx` with one sentence about the AI suggestion.
- `/codegen` after the API change.

### Docs

- [FEATURES.md](../docs/FEATURES.md): add `WeekPlanSuggestionService` under Ugeplan.
- [ai-data-boundary](../docs/adr/ai-data-boundary.md) IMP-001: add this task as a reuser of `ILlmClient`.

## Tests

API integration (`WeekPlanSuggestionTests.cs`), stub `ILlmClient` registered in the `WebApplicationFactory` (external HTTP dependency, allowed by [TESTING.md](../docs/TESTING.md)). The stub records the prompt it received.

- History selection: same class + course only, other class and other course excluded, override course respected, cap at 12 lessons / 6 weeks, holiday gap still finds lessons, target week's notes included.
- Redaction: a student name and a staff name in Description/Notes never reach the stub prompt; "maj" lowercase survives.
- Fill rules: Beskrivelse given → response `description` null and prompt contains the given text; both empty → both returned.
- Cold start → `limitedHistory: true`.
- School setting off → 403. Staff without `EditWeekPlan` on the slot → 403. Other tenant's class → 404.
- 31st call same day → 429. Budget exhausted → 429 for a paying school, 402 without a subscription. Invalid JSON twice → error ProblemDetails, one `LlmUsage` row per attempt.
- Nothing about the suggestion is persisted to `WeekPlanSlot` by the suggest call.

Playwright (one test in the existing ugeplan spec): open a lesson, click `weekplan-suggest`, fields fill with the stubbed text, Gem, text shows in the week view. Needs the stub LLM wired in the e2e environment (a fixed-response fake when `Llm__BaseUrl` points at a test value), or skip e2e and rely on integration tests if wiring a fake into Aspire costs more than the test is worth.

## Out of scope

- Chat or free-text instructions.
- Suggesting a whole week or several courses at once.
- Using parallel classes' plans, files' contents or Fælles Mål data.
- Suggestions for SFO ugeplan.
- Storing suggestions or showing an AI label to parents.

## Done when

- A teacher with edit rights clicks Foreslå indhold on a lesson with history and gets a sensible Danish next-lesson draft in under ~10 seconds, edits it and saves.
- Admin can turn it off; button disappears and API refuses.
- No student or staff name reaches the LLM in tests.
- Model picked from the eval and set in prod config.
