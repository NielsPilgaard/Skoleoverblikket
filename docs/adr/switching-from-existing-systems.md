---
title: 'ADR: Switching from an existing system is a product priority'
status: 'Accepted'
date: '2026-12-22'
authors: 'Niels Pilgaard Grøndahl'
tags: ['product', 'onboarding', 'migration', 'marketing']
supersedes: ''
superseded_by: ''
description: >-
  Most schools already run something (Skoleintra, Untis, Tabulex, Lectio,
  spreadsheets). Winning them means their data comes in without effort and
  keeps flowing from tools they keep. Migration help is free, importers for
  common systems are built features, any export format is supported on request
  from a few samples, and the public site leads with it. Reverses the PRD's
  paid-migration and no-migration-tooling lines.
---

# ADR: Switching from an existing system is a product priority

## TL;DR

Nearly every school already has a system. They won't switch if switching means rebuilding the schema and re-typing 300 students. So: **getting a school's existing data in, and keeping it in step with tools they keep using, is a first-class feature**, both in what we build and in what prospects see first. Migration help is free. Importers for common systems are product features, not consulting. Any other format is supported once a school sends a sample. The site says all this before it talks about features.

## Status

**Accepted**

## Context

- Our primary market (friskoler and private schools, see [PRD.md](../PRD.md#target-customer)) is mostly schools that are not new. They use Skoleintra/Forældreintra, a timetabling tool (gp-Untis, Tabulex, Lexon, tplan, GAS skema, PC-tavlen/Emos, Iterna), Lectio, or spreadsheets.
- The PRD said migration was a paid consulting add-on (~3.000 kr) and "do not build automated migration tooling as a free feature". Task [56](../../tasks/56-free-migration-help.md) already proposed reversing the price. This ADR makes the broader call.
- Switching cost is the main reason a satisfied-enough school stays where it is. Hanne won't trial a product that first costs her a week of typing.
- Timetabling tools aren't replaced by us: schools keep building their schema in Untis or Tabulex and need to bring it in every year and after changes. A one-time migration doesn't cover that.
- Lectio imports from all the timetabling tools above. Not doing so is a visible gap when a school compares.

## Decision

1. **Free migration help** for every school, during the trial too ([56](../../tasks/56-free-migration-help.md)).
2. **Importers are product features.** Self-serve, repeatable, with a preview before anything is saved: paste import for people (exists), per-klasse AI schema import (exists, [25](../../tasks/25-schema-import.md)), whole-school import from timetabling tools ([100](../../tasks/100-whole-school-schedule-import.md)), and our own tooling for doing migrations fast ([57](../../tasks/57-migration-cli.md)).
3. **Any format, on request.** Self-serve import stays the default and needs nothing from us. On top of it we offer migration: a school whose exports we can't read yet sends a few sample schemas as CSV, PDF or Excel. The more samples, and the more they differ (big and small klasser, samlæsning, aide, empty days), the better. We reply the same day, and within a few working days the school imports **the rest of its schemas itself** on the website. The app never dead-ends on an unknown file.
4. **Show it first.** The landing page (prices included) and the book-a-demo flow lead with "Vi flytter jeres data gratis, og vi kan indlæse jeres skema fra det I bruger i dag", naming the systems.
5. **Rank it high.** Tasks that remove switching cost rank above new modules in [tasks/INDEX.md](../../tasks/INDEX.md).

## Consequences

### Positive

- **POS-001**: Removes the main reason an existing school doesn't start a trial.
- **POS-002**: Repeatable importers keep schools that also use Untis or Tabulex, instead of losing them at the first schema change.
- **POS-003**: "Send us your file" is cheap to promise: a deterministic reader plus a test per format, and each one we build works for every school on that tool.

### Negative

- **NEG-001**: Support load: each new format is work we owe a school quickly. Accepted; we only build formats someone actually sends.
- **NEG-002**: Undocumented formats can change between vendor versions. Readers need tests from real layouts and clear errors.
- **NEG-003**: Migration help is time spent per school without direct revenue. Accepted as acquisition cost; the tooling in 57 keeps it small.

## Alternatives Considered

### Paid migration, no tooling (the old PRD line)

- **ALT-001**: **Description**: Sell migration as consulting (~3.000 kr), schools rebuild the schema by hand otherwise.
- **ALT-002**: **Rejection Reason**: Puts a price and a project in front of exactly the schools we need to win; doesn't help schools that keep their timetabling tool.

### Only the per-klasse AI import

- **ALT-003**: **Description**: Rely on [25](../../tasks/25-schema-import.md) for everything.
- **ALT-004**: **Rejection Reason**: Fine for a first move, too slow for 20 klasser every August, and it re-reads with AI what a fixed format gives exactly.

## Implementation Notes

- **IMP-001**: Sample exports contain staff names and initials. Per [ai-data-boundary](ai-data-boundary.md) they stay in the EU zone. Before an AI model sees one, run it through the local pseudonymisation tool ([102](../../tasks/completed/102-local-pseudonymizer.md)), which swaps names, initials and the school's own details for opaque identifiers and keeps the key on our machine. The pseudonymised file goes only to a Scaleway model, never to Claude or GitHub (decision 8). Test fixtures are made up by hand in the same layout. Delete the originals when the reader ships.
- **IMP-002**: Every importer shows a preview with matches, unmatched items and conflicts, and writes nothing until the admin confirms.
- **IMP-003**: Re-imports update in place (source keys on imported rows) and never silently delete content attached to future dates.
- **IMP-004**: Public copy names systems only by their product names, never with their logos or a claim of partnership.

## Related Decisions

- [ai-data-boundary](ai-data-boundary.md) — governs sample files and agent work on readers (IMP-001).
- [free-trial](free-trial.md) — migration help is free during the trial.
- [marketing-site-astro](marketing-site-astro.md) — where the switching message is published.
- [build-or-integrate](build-or-integrate.md) — the same idea for data going out to accounting and payroll.

## References

- **REF-001**: [PRD § Migration from competitors](../PRD.md#migration-from-competitors)
- **REF-002**: Tasks [56](../../tasks/56-free-migration-help.md), [57](../../tasks/57-migration-cli.md), [100](../../tasks/100-whole-school-schedule-import.md), [101](../../tasks/completed/101-switching-pages.md), [102](../../tasks/completed/102-local-pseudonymizer.md)
