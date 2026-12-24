---
title: 'Skift til Skoleoverblikket: siden der viser, at flytningen er nem'
purpose: 'Scope the public page and in-app copy that tell a school with an existing system exactly how its data comes in, per system, and that we help for free.'
description: >-
  New public page /skift-system on the Astro site: the systems we import from
  (Untis, Tabulex, Skoleintra, Lectio, Excel, any other on request), what to
  export from each, what we do and what the school does, and one button to ask
  for help. Linked from the landing page hero, the audience card, book-demo and
  the in-app Importer data page. Agent-readable. Part of the
  switching-from-existing-systems decision.
status: 'Completed'
---

# Skift til Skoleoverblikket

## TL;DR

A prospect with Skoleintra or Untis asks one thing first: "how much work is it to move?" The site doesn't answer today. The audience card even says help "kan købes som tillægsservice" ([index.astro](../../site/src/pages/index.astro), card "Skoler der vil skifte system"). Add one page, **/skift-system**, that answers it per system in plain Danish, and link it from where prospects decide. Decision: [switching-from-existing-systems](../../docs/adr/switching-from-existing-systems.md).

## Built (2026-12-23, branch `feat/101-switching-pages`)

`/skift-system` ([skift-system.astro](../../site/src/pages/skift-system.astro)), linked from the hero, the audience card, `/book-demo?emne=flytning`, Importer data and the setup wizard. Covered by `migration-help.spec.ts`.

Choices made while building:

- **Name**: `/skift-system`, as proposed.
- **Reply time**: "inden for 1–2 hverdage", not "samme dag". The form and the runbook promise 1–2 hverdage, and two public promises must not disagree. The [ADR](../../docs/adr/switching-from-existing-systems.md) still says same day.
- **Only Excel/regneark is marked "Indlæs selv"**. The rest say "Send det til os" until [100](../100-whole-school-schedule-import.md) ships a reader; change `selfServe` on the card then. The page also says any klasse's schema as Excel, CSV or PDF can be loaded by the school, which works today.
- **Menu paths** only for gp-Untis (its web help) and Tabulex (from task 100). No public documentation was found for the others, so their cards say what to send, not where to click.
- **Create the school first**, before sending us a schema: schemas hold staff names, and signup is where the databehandleraftale is accepted.
- **AI is mentioned** under personal data, because the self-serve schema import uses it.
- **The button appears twice**, at the top and the bottom, since the page is long on a phone.
- **The in-app line** is shared, so the setup wizard got the same link as Importer data.
- **No screen recording.** None of the promo clips shows the schema import. Record one with `/demo-video` if wanted.

## Context

- Public pages are the Astro site in `site/`. A new page needs `site/src/pages/<path>.astro` and a row in `site/src/lib/routes.ts` (title, llms.txt note, section, lastModified). See [FEATURES.md](../../docs/FEATURES.md#agent-readable-site).
- [56 Gratis flyttehjælp](../56-free-migration-help.md) changes the audience card copy and adds `/book-demo?emne=flytning` with "Hvilket system bruger I i dag?". This page links to that form; build 56 first or in the same PR.
- What we can import today: paste import of elever og forældre, medarbejdere, klasser, lokaler, bestyrelse (`/import`); per-klasse schema from Excel, CSV or PDF via AI ([25](../25-schema-import.md)). Coming: whole-school import from timetabling tools ([100](../100-whole-school-schedule-import.md)).
- Only claim what works when the page ships. List a system as "vi hjælper jer" until its reader exists, then as "indlæs selv".

## Proposed scope

### /skift-system

- Hero: "Skift uden at taste det hele ind igen." One line: we move your data for free, and we can read your schema from what you use today.
- **Tre trin**: 1. Send os jeres skema (eller indlæs det selv). 2. I sætter elever og forældre ind ved at kopiere fra jeres nuværende system (minutes, not hours). 3. Vi tjekker det sammen med jer.
- **Per system** (short cards, product names only, no logos, no partnership claims): gp-Untis, Tabulex, Lexon, tplan, GAS skema, PC-tavlen/Emos, Iterna, Skoleintra/Forældreintra, Lectio, Excel/regneark. Each: what to export (menu path where known), and whether it's self-serve or "send den til os".
- **"Bruger I noget andet?"**: send a few of your schemas as CSV, PDF or Excel (the more, and the more different, the better). We reply the same day, and within a few working days you can import the rest yourselves. Self-serve import is always there if you'd rather start now.
- What happens to personal data: students and parents are pasted in by the school; sample files stay in the EU and are deleted afterwards. Link to /databehandleraftale.
- One button: **Få hjælp til at flytte** → `/book-demo?emne=flytning`.

### Links to it

- Landing hero: a secondary link "Skifter I fra et andet system?" next to the main button.
- Audience card "Skoler der vil skifte system": new copy from 56 plus a link here.
- In the app, `/import` (ImportPage): a short line "Har I data i et andet system? Se hvordan" linking here, and the same "send os filen" offer.
- `llms.txt` note: "How a school moves from Untis, Tabulex, Skoleintra, Lectio or spreadsheets, and what we do for free."

## Out of scope

- Comparison tables against competitors' features or prices.
- A page per system. One page with sections is enough until search data says otherwise.

## Open questions

- Page name: /skift-system or /flyt? Pick the word prospects use when they ask.
- Does the page show a short screen recording of the schema import (from `/demo-video`)?
