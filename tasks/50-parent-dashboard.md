---
title: 'Parent dashboard'
purpose: 'Spec for the page parents land on: each child''s day, unread messages and quick links.'
description: >-
  Parents currently land on /foraeldrevisning/skema. Replace that with a
  phone-first dashboard: one section per child with today's lektioner, changes
  and lektier, then tiles with unread counts and the school's Links (task 43).
status: 'Ready'
---

# Parent dashboard

## TL;DR

- New landing page for parents. All their children on one page, no child picker.
- Each child's section shows the day inline: lektioner, changes (vikar, other fag) and lektier.
- Below: tiles to Skema, Ugeplan, Kalender, Beskeder and Kontaktbog, with unread counts, and the [Links card](completed/43-links.md).
- Phone-first. Size M. Owner: Agent.

## Context

Admin, staff and board each have a dashboard. Parents land directly on the schema view (`App.tsx` routes parents to `/foraeldrevisning/skema`). Surfaced while planning [43-links](completed/43-links.md), where parent-facing links needed a home beyond the sidebar.

## Decided (Niels, 2026-12-29)

- **Combined for several children**: one short section per child.
- **The day is shown inline**, with lektioner and lektier. After school hours it shows the next school day, by the same rule as the parent ugeplan (`preselectedDate()` in [isoWeek.ts](../web/src/utils/isoWeek.ts)), and the heading says which day it is.
- **Unread counts** on Beskeder and Kontaktbog.

## Defaults (not discussed with Niels)

- A tile the parent can't open, because the school doesn't have the module, is hidden. No upsell to parents.
- A holiday or a day without lektioner says so in one line ("Efterårsferie", "Ingen skole i dag").
- A section links to that child's full skema and ugeplan.

## Steps

- [ ] One read endpoint for the whole page, so a phone makes one request, in the service that owns the parent views. It returns only the caller's own children. Read [AUTHORIZATION.md](../docs/AUTHORIZATION.md) first.
- [ ] The page, with `LinksCard` reused, and the parent landing route pointed at it. Skema keeps its own route and menu item.
- [ ] Show aflyste lektioner and changed lokaler if [93](93-cancelled-and-changed-lessons.md) is built.
- [ ] Integration tests: a parent with two children in different klasser sees both, and never another family's child. One Playwright test on a phone-sized screen.
- [ ] Help article for parents, and the landing page card in `web/src/content/features.ts`.
