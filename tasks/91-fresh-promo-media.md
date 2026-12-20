---
title: 'Fresh promo media from the seed-demo schools'
purpose: 'Spec for re-recording the promo videos and re-taking the public-site screenshots in a realistic seeded school, with real logins for every role.'
description: >-
  The site's screenshots and promo clips are stale and were filmed in the dev
  Debugskolen, renamed on screen and full of E2E leftovers. Switch the
  demo-video skill to Lærkely Friskole from seed-demo (task 80), which has a
  year of data and real admin, lærer and forælder logins. Then re-record the
  clips, add a staff phone clip, re-take the landing screenshots and show the
  videos on skoleoverblikket.dk.
status: 'Built, waiting for a Safari check'
---

# Fresh promo media from the seed-demo schools

## TL;DR

- The landing screenshots and the promo clips show an old UI and the dev Debugskolen. The recorder renames Debugskolen to Lindely Friskole while filming and has to hide E2E rows.
- `seed-demo` (task 80) makes **Lærkely Friskole** (100 students, which matches the typical customer) and Hyldebakkeskolen (300). Both have a year of ugeplan, fravær, messages and files, and every admin, lærer and forælder has a login (password `Skole-demo-2026`, logins in `loadtest/.logins/<slug>.json`). The data is the same on every run, and re-running `seed-demo` (~30 s) resets both schools.
- Film everything in Lærkely Friskole. Hyldebakkeskolen is for shots that need a bigger school. Don't use Storskolen or Typeskole: they are sized for load, and the Typeskoler have admin logins only.
- Real logins close the demo-video skill's "Known gap": the parent clip uses a real parent login instead of the admin preview, and a staff phone clip becomes possible.

## Built 2026-12-20 (branch `feat/91-fresh-promo-media`)

Five clips (`skema-konflikt`, `vikardaekning`, `ugeplan`, `foraeldre-mobil` and the new `medarbejder-mobil`), re-taken screenshots, and a landing page that plays the clips. Covers [78](completed/78-landing-promo-videos.md) too.

Left for Niels:

- [x] Approve the Danish copy of the new landing blocks: Søgning, Vikardækning, Medarbejdere, Ugeplan, Forslag til ugeplanen, Klassechat and Notifikationer (2026-12-20).
- [ ] Check autoplay, loop and reduced motion in Safari on a Mac and an iPhone. Chromium, Firefox and Playwright's WebKit pass.

Choices made:

- **Film day.** Filming took place on a Sunday, so the clips were recorded against an API whose clock said Tuesday 15 December 2026, seeded for that day. The skill has this as `film-day`.
- **Clips load on first play.** The sources are attached when a clip scrolls into view, so the first paint doesn't wait for any video, and nothing autoplays with reduced motion.
- **A pause button on each clip.** Not in the plan. WCAG 2.2.2 asks for a way to stop motion that runs longer than five seconds.
- **Konfliktkontrol stays a screenshot**, because `skema-konflikt` already shows the conflict in the Skemabygger block.
- **`forældre.png` is replaced** by a phone still from the parent clip. `gruppebesked.png` and `medarbejdere.png` were unused and are deleted. `og-image.png` doesn't show the app, so it stays.
- **`setup-demo-school.mjs` is retired.** No clip uses Debugskolen any more.
- **Name check, 20 December 2026.** UVM's institution register has no Lærkely or Hyldebakke school. Web searches for both schools and eight of the staff names on screen found no match.

## Scope

1. **Demo-video skill** (`.claude/skills/demo-video/`, gitignored and only on Niels's machine: `SKILL.md`, `scripts/lib.mjs`):
   - `login()` takes a role and reads the person from `loadtest/.logins/laerkely-friskole.json`. Debugskolen stays the fallback for clips not yet moved.
   - Drop the Debugskolen → Lindely Friskole rename when filming a seed school.
   - Replace the reset steps in `setup-demo-school.mjs` with "run `seed-demo`", or retire the script if nothing needs it any more.
   - Fix the output path. The clips still write to `web/public/media/promo`, but the public site moved to `site/` (#215), where the clips are `site/public/media/promo/*.mp4`.
   - Update the workflow, the "Known gap" and the "Whole schools" sections of the skill.
2. **Clips** (`clips/*.mjs`): point `skema-konflikt`, `vikardaekning`, `ugeplan` and `foraeldre-mobil` at the seed school's classes and staff instead of 4.A, 4.B and Henrik. `foraeldre-mobil` logs in as a real parent.
3. **New clip** `medarbejder-mobil`: a lærer's phone, Min oversigt → today's schedule → a vikartime.
4. **Screenshots** for [site/src/pages/index.astro](../site/src/pages/index.astro): re-take `forældre.png`, `schema_1a.png`, `schema_1a_conflict.png` and `staa-maal-med.png` in `site/src/assets/media/`. Also re-take `og-image.png` if it shows the app.
5. **Show the videos on the site.** Nothing in `site/src` references `site/public/media/promo/*.mp4` or `site/public/media/{gruppebesked,medarbejdere}.png` today. Either use them on the landing page (with `.webm` and `.mp4` sources, muted, autoplay, loop, a poster frame and `prefers-reduced-motion` respected) or delete them.

## Before publishing

- **Name check.** A web search on 2026-12-19 found no real school called Lærkely Friskole or Hyldebakkeskolen. Check the UVM list of approved friskoler and private grundskoler once more.
- **People on screen.** The names are generated from common Danish names. Look over the frames for a full name that matches a real person at a real school, and change it in the generator if one does.
- **Dates.** The seed data is anchored to the day it runs. Re-seed right before filming so "today" has lessons and isn't a weekend or a holiday.

## Done when

- Every landing clip and screenshot is filmed in Lærkely Friskole with the current UI, and nothing on screen was renamed or hidden.
- Each clip ships as `.webm` and `.mp4` per the skill's post-process, under `site/public/media/promo/`.
- The landing page shows the new media, and no media file is left unreferenced.
- The demo-video skill documents the seed-demo workflow, and `ryni` passes.
