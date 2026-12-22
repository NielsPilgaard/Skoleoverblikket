---
title: 'Assistant: type what you want to do'
purpose: 'Spec for one box in the app where staff type what they want ("meld Frank syg") and get the right page or form, already filled in.'
description: >-
  One box on laptop and phone. Typing finds people, classes, rooms and pages
  with no AI. A sentence goes, with names replaced, to our EU model, which picks
  one of three: a form to open filled in ("meld Frank syg"), a question about the
  school ("hvem har 1.a nu?") or a help article ("hvordan tilføjer jeg en
  lærer?"). The server writes the answers from our data and articles, never the
  model. She presses the last button herself, unless she turns on full auto,
  which has undo and a log.
status: 'Draft'
---

# Assistant: type what you want to do

## TL;DR

- Hanne types **meld Frank syg** and lands on Vikardækning with the absence form open: Frank, today. She checks it and presses **Meld fravær**, as she does today.
- **By default the assistant never saves, sends or deletes.** It opens a page or fills in a form that already exists. Permissions, conflict checks, module gates and confirmations stay where they are.
- Each person can turn on [full auto](#full-auto): clear orders are carried out at once, with **Fortryd** and a log.
- Plain lookups ("1.a", "Frank", "ferieindmelding") need no AI and answer while she types.
- It also answers questions: about the school today ("hvem har 1.a nu?") and about how to do things ("hvordan afslutter vi skoleåret?", "kan jeg lægge et logo ind?").
- **The model only sorts.** It picks the action, the question type or the help article. The server writes the answer from the database or shows the article, so the model can't invent a feature, a lesson or a step.
- One question, one answer. Not a chat, and no conversation memory.
- The model is ours: Scaleway, in the EU, under [ai-data-boundary](../docs/adr/ai-data-boundary.md). No outside AI can connect. An MCP server was rejected on 2026-11-18 and again on 2026-12-13.
- The pattern is proven in our sibling repo Kupro (voice control). See [What Kupro teaches](#what-kupro-teaches).

## Why

- Hanne knows what she wants to do, not which menu it is under. The sidebar has more than 20 pages.
- On a laptop, where Hanne works, there is no search at all. It exists only in the phone's Mere sheet (`BottomBar`, `lg:hidden`).
- "Meld Frank syg" while the phone rings is the moment when fewer clicks matter most.

## What it does

| She types | What opens | Who |
|---|---|---|
| "1.a", "Frank", "ferieindmelding" | The record or page. No AI. | Same scope as `SearchService` and the sidebar |
| "meld Frank syg", "Frank er væk til onsdag" | Vikardækning with `StaffAbsenceForm` filled in: person and dates | Admin |
| "jeg er syg i dag" | `/mig/fravaer` with the form filled in | Staff, for themselves |
| "find vikar til 1.a" | The absence that leaves 1.a without cover, at that lesson. Several: pick from a list. None: "1.a mangler ikke vikar i dag", with a link to Vikardækning. | Admin |
| "skriv til alle i SFO'en: vi mødes kl. 16" | Beskeder with the group message open: audience chosen, text filled in | Whoever may send to that audience |
| "skriv til forældrene i 3.b" | The same, audience 3.b's parents | Same |
| Anything else | "Det kan jeg ikke hjælpe med endnu", the nearest articles and pages, and our e-mail address | All |

### Questions about the school

A fixed list, each answered by a query and a sentence the server fills in, with a link to the page behind it:

| She asks | Answer | Who |
|---|---|---|
| "hvem har 1.a nu?", "hvad har 1.a på torsdag?" | "1.a har dansk med Anne Lise i Lokale 4 til kl. 10.15." Outside lessons: the next one. | Admin, staff |
| "hvor er Frank nu?" | The lesson Frank teaches now, or "ingen lektion lige nu" | Admin, staff |
| "er musiklokalet ledigt?", "hvilke lokaler er ledige kl. 10?" | Free or busy until when, or a list | Admin, staff |
| "hvem er syg i dag?", "er Frank syg?" | Who is registered absent, without the note | Admin |
| "mangler vi vikar i dag?" | Lessons without cover | Admin |

The answer follows the same access rules as the page it links to. Someone who asks for more than they may see gets "Det har du ikke adgang til".

### Questions about how to do something

The answer is a short help article we have written: a title, three to six steps and a button to the page. The model picks the article, and the app shows it word for word.

| She asks | Article |
|---|---|
| "hvordan tilføjer jeg en ny lærer?" | Add a medarbejder and send the invitation → Medarbejdere |
| "hvad gør vi, når skoleåret slutter?" | The whole checklist: Årsrul, next year's skemaer, holidays, staff who leave → Årsrul |
| "kan jeg lægge et logo ind?" | Yes, and where → skolens indstillinger |
| "hvordan melder jeg en fejl?" | Write to us by e-mail. Becomes the Tilbagemelding button when [45](feedback/45-feedback-capture.md) ships. |

Questions in other languages are understood, but the answer is Danish, like the rest of the product.

## Learning from what it can't answer

Everything the assistant can do is something we prepared, so the list of questions it failed on is the list of what to build next. People choose whether we get to see them.

### Asking for permission

- **The help comes first, the question is one quiet line**: "Vil du hjælpe os med at lære det?" under the answer. Pressing it shows the text and the choices below. Ignoring it sends nothing. (Niels, 2026-12-14, over asking right away or waiting until Oversigt.)
- **Two ways to fail.** It says "Det kan jeg ikke hjælpe med endnu", or it answers or opens a form and she presses **Det var ikke det, jeg mente**. We can't detect the second kind ourselves.
- **Off until she says yes.** Behind the line, the box asks "Må vi gemme spørgsmålet, så vi kan lære det?" and shows the exact text that will be sent, names already replaced. Choices: **Send denne**, **Send altid** and **Nej tak**. "Nej tak" isn't asked again.
- She can change it on Min konto. Turning it off also deletes what she has sent. The consent belongs to the person, not the school. With the school's AI switch off, nothing is sent.
- Without consent we count the failure and its type, never the text. That also shows how much we don't see.

### What is stored

`AssistantMiss`, in our own PostgreSQL and owned by `AssistantMissService`: the redacted text, what went wrong, what it answered, admin or staff, the page she was on, app version, school, sender and time. The sender is stored only so that withdrawing consent can delete it, and the backoffice doesn't show it.

- Redaction misses names the school hasn't registered, so treat the text as personal data: backoffice only, never in Serilog, elmah, Grafana, e-mail, GitHub or Claude.
- The text is deleted after 90 days, when consent is withdrawn and when the school is deleted. The group below keeps its status, note and test sentence.

### The backoffice page: Ubesvarede spørgsmål

A to-do list, not a log. SuperAdmin only, next to the existing backoffice pages.

- **One row per question, not per event.** The same text apart from case, punctuation and names lands in one `AssistantMissGroup`, with how many times, how many schools and when last. Most asked first. Rows can be merged by hand when two wordings mean the same.
- **Status**: Ny, I gang, Løst, Gør vi ikke. Open ones are shown by default, with a count in the menu. Status can be changed for several rows at once.
- **Filters**: status, type (not understood, wrong answer), what it answered, admin or staff, school, period and free text. Filters are kept in the URL.
- **Løst means checked.** **Prøv igen** runs the question through today's version and shows the new answer. After a release, **Prøv alle åbne** does it for the whole list and suggests which to close. This runs on our own AI budget, not the school's.
- **It reopens itself.** A question marked Løst that fails again on a newer version goes back to Ny, marked "igen". Gør vi ikke stays closed.
- **From question to fix**: choose the right action, question type or article, and **Kopiér som testsætning** gives a line for the corpus. It can't be copied until Niels has replaced anything personal with invented names, because the repo is public. A note field holds the task or PR link.

## Full auto

Off by default. A setting on Min konto, **Udfør uden at spørge**, that belongs to the person, as `voiceAutoApply` does in Kupro. Niels decided on 2026-12-14: undo and a log, messages to staff wait 60 seconds, and messages to parents always ask. The other details are proposed.

### When it acts by itself

Only when all of this is true. Otherwise it fills in the form as usual:

- She gave an order ("meld Frank syg"). A statement ("Frank er syg"), a question or a "not" is never carried out.
- Every person and class matches exactly one record, and every date is understood.
- The existing checks pass: role, module, conflicts and overlapping absence.

| Order | Full auto |
|---|---|
| "meld Frank syg", "jeg er syg i dag" | Reports the absence |
| "skriv til alle i SFO'en: vi mødes kl. 16" | Sends after 60 seconds. The subject is the first words of her own text. |
| Messages to parents | Always asks: hundreds of people outside the school. |
| "find vikar til 1.a" | Opens the list. Choosing the person is hers. |
| Deleting anything | Always asks |

### Undo

- The box says what it did, with **Fortryd**: "Frank Mortensen er meldt fraværende i dag." The message stays until she closes it or types something new, and undo is in the log afterwards.
- **Absence**: undo is its own method, `StaffAbsenceService.UndoAssistantReportAsync`, not `DeleteAsync`. It needs four things `DeleteAsync` doesn't do:
  - **Staff can undo "jeg er syg i dag".** `DeleteAsync` refuses staff once the absence has started, which today is from the first day. Undo allows the person who reported it to take it back until the end of the day it was reported, and only an absence the assistant created (it has a log row). After that it is an ordinary absence, and only admins can delete it. The normal delete rules don't change.
  - **Admins are told.** They were notified of the absence, and deleting doesn't notify them.
  - **Vikarer booked since are named first.** Deleting removes them, so when there are any, undo says who and asks first.
  - **Released bookings come back.** Reporting the absence freed the lessons where the person was vikar. The log row records which bookings were released, and undo books the person again where the lesson still has no vikar. Where someone else was booked since, it leaves that booking and says which lessons stay with them.
- **Messages can't be called back**: today the e-mails go out while the request runs. So a message waits 60 seconds on the server, with a countdown and **Fortryd**. It is stored with a send time, so it survives a restart and goes out even if she closes the browser. After that the log says "Sendt", without undo.

### The log: Udført af assistenten

- What was done, for whom, when, by whom, and whether and by whom it was undone, with a link to the record. Each person sees their own under Min konto. Admins see the whole school's.
- Only what the assistant did by itself. When she presses the button, it is an ordinary absence or message.
- It never holds what she typed (D7), and it says "fravær", not "syg".
- An undo keeps the row: the absence is gone, so the row loses its link and shows "Fortrudt af Hanne Thomsen kl. 10.22". The row holds only the person, the dates and the action, so nothing about the absence is left that the person couldn't see in the log.
- Rows go with the school, and with the absence or message when it is deleted in other ways than undo. Undone rows go with the retention job.

## Decisions

Niels decided on 2026-12-13: D10, D11, and that it answers questions about the school (D12) and how to do things (D13). On 2026-12-14: D1, D2, D14 and D15. D3–D9, how D12 and D13 produce the answers, and the other details of full auto are still proposed.

- **D1. It fills in, she presses, by default.** A wrong guess costs one click on Annuller, not a sick note for the wrong Frank or a message to 300 parents.
- **D2. Never guess a person.** Two called Frank: show both and let her choose. No match: say so and open the form with the person empty.
- **D3. A question or a "not" never opens a filled-in form.** "Er Frank syg?" gets an answer. "Frank er ikke syg alligevel" opens his absence and deletes nothing. Also with full auto on.
- **D4. Names never reach the model.** Registered names become `[person 1]`, and the server maps them back, so the model only sees "meld [person 1] syg". The input goes through `RedactedText`, which `LlmClient` requires. Two things `PiiRedactor` doesn't do today:
  - It only matches names that start with a capital letter, and people type "meld frank syg". The assistant must match any case, with care for names that are also words (Maj, Bo, Ask, Liv).
  - It needs numbered placeholders that can be mapped back, including first name only and genitive ("Franks").

  A name the school hasn't registered does reach the EU model. The ADR allows that.
- **D5. The note field stays empty.** "Syg" chooses the action and isn't written into the absence: it is health data the form doesn't need.
- **D6. Message text is her own words.** The assistant moves the text she typed into the form and doesn't write or improve messages. The server drops text that isn't in what she typed.
- **D7. Nothing she types is stored or logged**, unless she agrees to send a question that failed (D14). The command goes in a POST body, not the URL, and reaches the form through router state, not query parameters. We count action, article, outcome and latency only.
- **D8. Who.** Admins and staff. Not parents or the board. The model is only offered the actions the caller may use. The page or endpoint still decides.
- **D9. Cost.** Included in Basis, on the school's existing monthly AI budget ([PRICING.md](../docs/PRICING.md#ai-use)), with a per-user daily cap like [66](66-ai-weekplan-suggestions.md). When the budget is spent or the model is slow or down, the box still works as a search.
- **D10. SFO-personale is everyone on an SFO shift** (`SfoShiftStaff`). It becomes a new `SfoStaff` audience, also in the normal message form. Today group messages go to all staff or by role, and Pædagog isn't the same as SFO.
- **D11. One AI switch per school**: **Tillad AI-funktioner** (`School.AllowAiFeatures`, on by default). It covers this, [66](66-ai-weekplan-suggestions.md), [46](feedback/46-feedback-ai-triage.md) and skemaimport. Whichever ships first builds it. When it is off, the box is a search that also finds help articles.
- **D12. It answers questions about the school**, from a fixed list of question types. The data goes from the database to the screen and never to the model.
- **D13. It answers how-to questions with articles shown word for word.** No generated text in v1. Kupro plans generated answers (its task 054), but a wrong step costs Hanne more than a slightly long article does. Revisit if the articles don't answer what people ask.
- **D14. Failed questions are collected with opt-in and worked through in the backoffice**, not read from logs (Niels, 2026-12-14). See [Learning from what it can't answer](#learning-from-what-it-cant-answer). The details there are proposed.
- **D15. Full auto is a choice per person**, with undo and a log. See [Full auto](#full-auto).

## What Kupro teaches

Code in `../Kupro`: `src/Kupro.Api/Features/Voice/`, `web/src/features/voice/`, `tests/Kupro.Tests/Voice/`. Specs: its tasks 036 (voice control), 048 (understanding) and 054 (Ask Kupro).

- **Copy**: reading a command changes nothing, and one JSON answer with a fixed list of actions is enough. No agent loop and no tool calls. Every target is checked against the tenant before it is returned. Several matches become choices.
- **Copy**: the corpus is the spec. The owner's first real command failed ("Markér KCM-1 som færdig"), so they wrote 587 test sentences. We start with the corpus.
- **Copy**: reasoning off. Their median went from 4.4 s to 0.5 s, and 1,000 commands cost about €1.31 with `deepseek-v4.1-flash`. Expect the same order of magnitude here, and measure it.
- **Copy**: "apply without asking" is stored on the user, and unclear commands are still held back for a look. Undo sits in the confirmation.
- **Plan for**: on bad days Scaleway took 4–9 s for any answer. Stop waiting after a few seconds and show search results instead.
- **Skip**: their 1,150-line offline reader. Search already covers lookups without AI, and our cost per command doesn't justify it. Revisit if latency does.

## Phases

### Phase 0: prototypes and picks

- [x] [Clickable prototypes](https://claude.ai/artifact/LEt3hzWxmZ6hBHdnEXjCvc) for laptop and phone: three places for the box, three ways of asking permission, the list while typing, "which Mette?", answers, articles, "can't help", slow AI and AI off. Source: [prototypes/90-assistant](../prototypes/90-assistant/app.js).
- [x] Niels picks a layout.
- [x] Niels decides on messages to parents and the 60 seconds (2026-12-14).

**Pick (2026-12-14): A1.** The box is at the top of the sidebar on every page, with "Hvad vil du?" above the field and "Fx: meld Frank syg" in it. The field and its results stay inside the sidebar, and long names wrap (changed 2026-12-20: growing out of the sidebar looked broken). On the phone it is the search field in Mere. Permission is asked with one quiet line.

### Phase 1: search on laptop, no AI

- [x] The box on laptop and phone, with what Mere already has: `recordSearch.ts` for records and `navItems` for pages. Useful by itself and ships alone. Built 2026-12-18: `SidebarSearch` for staff and admins (parents and board aren't users of the assistant, D8), arrow keys and Enter, Escape empties it. The placeholder gives examples that work without AI ("Fx: 1.a, vikar, ferie") until Phase 3.
- [x] Synonyms for pages ("sygemelding" finds Vikardækning, "ringetider" finds the right settings page): `pageKeywords.ts`, shared with Mere. A label match ranks above a keyword match, and keywords need three letters.

### Phase 2: help articles

Comes before the commands because it is useful without AI: the box finds articles by title and keywords while she types.

- [x] 30 articles in Danish, one per thing people do: add a medarbejder, class, elev, forælder, lokale or fag, build a skema, import a skema, ringetider, absence and vikar, meld dig syg, ferietilmelding, ugeplan, SFO, files, messages, the end of the school year, logo, passwords, invitations, import, export, subscription, report a bug, holidays, fremmøde, stå mål med, bestyrelse, links. **Niels reads them.**
- [x] Written from the code: every button name was looked up in the page that shows it. Not yet clicked through step by step in the running app; Niels's read covers that.
- [x] Markdown files in `api/Skoleoverblikket.Api/HelpArticles/` (embedded resources), front matter `title`, `keywords`, `page`, `roles`. `GET /api/v1/help-articles`, Admin and Staff; parents and board get 403. `HelpArticlesTests` fails when an article's page isn't in `navItems.tsx` for the role it is served to, and when an article has no keywords or not 3–6 steps.
- [x] AGENTS.md: a change to how something is done updates its article in the same PR.
- [ ] Show the same articles publicly on the site: moved to [76](76-agent-quotable-content.md) Phase 5 (more pages for SEO). The files are plain Markdown, so the Astro site can read them.

Choices made in Phase 2:

- **Roles**: admins get articles marked `admin`, other staff those marked `staff` (as the search endpoint uses `IsInRole(Admin)`). Staff-only articles such as "Meld dig syg" (Mit fravær) aren't shown to admins, who report absence for others under Vikardækning.
- **Search, no AI**: title and keywords only, not the body. Question words and small words ("hvordan", "jeg", "ny") are dropped. A typed word counts when it starts an article word, or an article word of four letters or more starts it ("tilføjer" finds "tilføj"). An article shows when at least half the words count, at most four, after pages and records. Enter opens the first article when no page or record matches.
- **Module off**: an article whose page isn't in this person's menu is hidden (e.g. Beskeder without the parent module). The bug-report article has no page and always shows.
- **Article page**: `/hjaelp/:slug`, not in the sidebar: the steps, "Gå til {page}" and Tilbage.

### Phase 3: commands and questions

- [ ] **Corpus first**: at least 150 Danish sentences with the expected action: typos, lower case, no punctuation, dates ("til onsdag", "resten af ugen"), two people with the same name, questions, negations, how-to questions and things we can't do. Invented names only, as the repo is public.
- [ ] `AssistantService` and `POST /api/v1/assistant/interpret`, roles Admin and Staff, rate limited. Returns an action with ids and display names, an answer, an article, choices, or "not understood". The prompt holds the actions, the question types and the article titles the caller may use. It reads other features' tables and writes nothing but the usage row.
- [ ] Dates are worked out by the server. The model returns what was said ("onsdag"), because the eval in [25](25-schema-import.md) showed that models miscount weekdays.
- [ ] `LlmClient` needs a timeout and a lower output limit per call: today it allows 16,000 tokens and two attempts. A call stopped by the timeout must still count towards the budget.
- [ ] Questions about the school: one service method per question type, on current schemas, holidays and substitutes. "Who has what now" is the same query [88](88-record-detail-pages.md) needs, so whichever comes first builds `ScheduleTodayService` and the other reuses it. Use `SchoolDayCalendar.Today()`, because `SchedulesController` uses the UTC date.
- [ ] The AI switch (D11), if 66 hasn't built it.
- [ ] Web: action → route and prefill in one typed map, so `tsc` fails when an action has no page. `StaffAbsenceForm` already takes `initial`. The group message form keeps its state locally and needs an initial value.
- [ ] The `SfoStaff` audience (D10). `MessagesController` is a legacy controller, so its group-message logic moves to a service in the same PR.
- [ ] Model eval on the corpus, and the cheapest good-enough model in `Llm__Models__*`.
- [ ] Sub-processor list: the AI purposes in `dataProcessing.ts` don't cover this. Add it when it ships, with the 30-day notice to schools ([89](89-dpa-v1-2.md)).
- [ ] Landing page card, [FEATURES.md](../docs/FEATURES.md), [AUTHORIZATION.md](../docs/AUTHORIZATION.md) and IMP-001 in the ADR.

### Phase 4: learning from failures

Ships together with Phase 3 or right after it, because the first weeks of use teach us the most.

- [ ] Legal first, with [89](89-dpa-v1-2.md): improving the product is our own purpose, not the school's. Settle whether the person's yes is enough or the school must also agree in the DPA, and update the privacy policy.
- [ ] `AssistantMiss` and `AssistantMissGroup` (`/add-migration`), `AssistantMissService`, and the consent on Min konto.
- [ ] Deletion in the existing retention job, in `SchoolDeletionService` and when consent is withdrawn. Include the rows in the school export if the DPA work says so.
- [ ] Backoffice page with list, filters, status, merge, retry and copy. It reads across schools, so `IgnoreQueryFilters()` needs a comment and a tenant-isolation test.
- [ ] Retry needs a budget that isn't a school's: `LlmUsage.TenantId` is required today.

### Phase 5: full auto

After Phases 3 and 4, so we know how often it misunderstands before it acts alone.

- [ ] `AssistantAction` (`/add-migration`): person, action, record, time, undone by and when, the vikar bookings an absence released, and a send time for waiting messages. The record link is nullable, so an undone row survives. Owned by `AssistantActionService`.
- [ ] `POST /api/v1/assistant/actions` and `/actions/{id}/undo`. `interpret` still writes nothing. They call the owning services (`StaffAbsenceService`, the message service from Phase 3) with the same role and policy checks as the normal endpoints. Sending the same request twice acts once.
- [ ] The server decides whether an order is clear enough. The browser can't ask for full auto on an unclear one.
- [ ] Waiting messages: a background job sends them when due, exactly once. Check the sender's access again at that moment.
- [ ] The setting on Min konto, the confirmation with **Fortryd**, and the log.
- [ ] `StaffAbsenceService.UndoAssistantReportAsync`: the same-day staff rule, admin notice and restoring released bookings, as in [Undo](#undo).
- [ ] Deletion with the record (not on undo), in `SchoolDeletionService` and in the retention job.

### Phase 6: voice (deferred)

**Deferred by Niels on 2026-12-15.** It isn't clear that schools want it, and sending recordings with staff names to a speech service may cost more trust than voice gains. First ask schools whether they want to talk to it. If they do, run the eval below before building anything.

Hold to talk, and the words land in the box as if typed. Everything after that is the same. A Danish model is likely needed (Niels, 2026-12-14), so the eval decides. [45](feedback/45-feedback-capture.md) can use the same result for its mic button.

**Speech to text, the candidates** (checked 2026-12-14):

| | Scaleway `whisper-large-v3` | syv.ai Hviske |
|---|---|---|
| Danish, letters wrong on CoRal v3, read aloud / conversation | 10.1 % / 27.5 % | 3.6 % / 11.4 % (v5.3, [syv.ai's own figures](https://huggingface.co/syvai/hviske-v5.3)). v6 is newer. |
| Access | API, OpenAI-compatible | [API](https://platform.syv.ai/docs), OpenAI-compatible. The weights are CC BY-NC, so running it ourselves needs a commercial licence and a GPU. |
| Price | €0.003 per minute | Shown after login, with free monthly credits |
| Data | France, already our sub-processor | Hetzner, Nürnberg. Says audio and text aren't stored or used for training. [Standard agreement](https://platform.syv.ai/compliance/databehandleraftale) ready to sign. New sub-processor for us. |

The open Røst v3 model (CoRal) may be used commercially but needs our own GPU, which is over our infrastructure budget.

**The eval**

- [ ] Ask a few schools whether they would talk to it, and whether names in recordings worry them.
- [ ] 60 sentences from the corpus, read by at least five people: different ages and dialects, laptop and phone, some with school noise. Invented names only. Include the hard ones: "1.a" and "3.b", Mette and Mads, "halv elleve", "SFO'en".
- [ ] The readers agree to it. The recordings are personal data: they stay with Niels and the two providers, never in the repo, GitHub or Claude. Delete them when the choice is made.
- [ ] **Measure what matters: did the right form open with the right person and date?** Then names right, word errors, and time from letting go to text (p50 and p95).
- [ ] Test names two ways: Hviske's word list (`vocab`), and our own matching of what was heard against the school's names. Prefer ours if it is as good, because then no list of names is sent along.
- [ ] Proposed rule: choose Hviske if it gets at least 5 percentage points more commands right. Otherwise stay on Scaleway and avoid another sub-processor.

**Before it ships**

- [ ] D4 changes: the language model still doesn't get names, but the speech model hears them. The audio is never stored by us or logged.
- [ ] If syv.ai is chosen: sign the agreement, add it to the sub-processor list with the 30-day notice to schools ([89](89-dpa-v1-2.md)), and change the [AI data boundary ADR](../docs/adr/ai-data-boundary.md), which names Scaleway as the only EU AI.
- [ ] The heard text is always shown in the box. Proposed: full auto only fills in forms for spoken orders, until the eval shows that names are heard correctly.
- [ ] The cost counts towards the school's AI budget.

**Reading answers aloud** is a separate question with its own eval. The candidate is syv.ai's Plapre 3: open weights (CC BY, commercial use allowed) or the same API at 1 kr. per 1,000 characters. Three to five Danes listen blind to 20 of our answers with names, times and classes, and say whether they'd want it. First settle whether anyone needs it: "Karen Bach er meldt fraværende" read aloud in an office can be heard by parents and pupils. Off by default if it is built.

### Phase 7: later, each on its own

- More actions, chosen from Ubesvarede spørgsmål and what schools ask for: "book ferie", "udskriv 2.b's skema", "tilføj elev".
- More question types and articles, from the same list.
- Tell the people who asked: "Nu kan jeg svare på det, du spurgte om."

## Tests

API (`AssistantTests.cs`, stubbed `IChatClient` that records the prompt):

- "meld frank syg" returns the right staff id, and no registered name reaches the prompt, in any case or in the genitive.
- Two people called Frank return two choices. An unknown name returns none.
- "Hvem har 1.a nu?" gives the right lesson during, between and after lessons, on a holiday, and with a substitute. No schedule data reaches the prompt.
- Staff asking "hvem er syg?" are refused. Nobody sees the absence note.
- The four how-to examples above each return their article. Nonsense returns none.
- Without consent, a failed question stores no text. With consent, the stored text has no registered names. Withdrawing deletes the person's rows.
- The same question from two schools becomes one group with count 2. A solved group reopens when it fails on a newer version, and "Gør vi ikke" doesn't.
- Only superadmins can read the misses.
- Interpreting creates no absence, message or vikar booking, also with full auto on.
- Full auto: "meld Frank syg" creates one absence and one log row. Two called Frank, an unknown name, a question or a "not" creates none. Off by default, and one person's choice doesn't affect another's.
- Undo removes the absence and tells the admins. With a vikar booked since, it asks first. Nobody can undo for another school.
- Staff can undo their own "jeg er syg i dag" the same day, not the next day, and not someone else's. An ordinary absence still can't be deleted by staff once it starts.
- Undo books the person again as vikar where the absence released them and the lesson is still uncovered. A vikar booked since is kept.
- After undo the log row is still there, says who undid it, and has no link.
- A message to parents is never sent by full auto.
- An undone message is never sent. One that isn't undone is sent once, also after a restart.
- Staff can't get the admin actions. Parents and board get 403. A person or class from another school is never returned.
- Budget spent, timeout and invalid JSON each give a clear status, and search still works.

Playwright: type "meld Frank syg", see the filled-in form, press Meld fravær and find the absence in the list. Ask "hvordan tilføjer jeg en ny lærer?", see the steps and follow the button to Medarbejdere. One test on phone, one on laptop.

Corpus eval, run by hand against the real model when the prompt or model changes: at least 95 % on clear sentences, and 100 % on questions and negations.

## Out of scope

- Deleting anything directly. Saving or sending directly, unless the person has turned on full auto.
- Reading messages, kontaktbog, ugeplan or files, so nobody else's text can steer the model.
- Questions about individual students, and parents or board as users.
- Free-form questions about the data, such as "hvor mange timer har vi brugt på matematik i år?". Only the listed question types are answered.
- Access for outside AI tools (MCP, API keys).

## Done when

- Hanne can do all three without knowing the menu: "meld Frank syg", "find vikar til 1.a" and "skriv til alle i SFO'en".
- "Hvem har 1.a nu?" gets a correct answer, and so do the four how-to questions above.
- Nothing is saved or sent until she presses the normal button, unless she turned on full auto. Then she can undo it and find it in the log.
- No registered name reaches the model in tests.
- Niels can open the backoffice, see the most asked question we fail on, fix it, retry it and mark it Løst.
- With AI off, the box is still a working search that finds help articles.
