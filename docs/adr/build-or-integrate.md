---
title: 'ADR: Build what we do better, connect to the rest, files first'
status: 'Accepted'
date: '2026-12-22'
authors: 'Niels Pilgaard Grøndahl'
tags: ['product', 'integrations', 'scope']
supersedes: ''
superseded_by: ''
description: >-
  We build a school function ourselves only if we can do it better or cheaper
  for Hanne; otherwise we connect to the system the school already uses for it
  (accounting, payroll). Skoleoverblikket stays the source of the school's
  people and hours and never moves money or calculates pay. A connection
  starts as a file Hanne downloads and imports, and becomes a live sync only
  when the file is too hard for her or many schools use the same system.
  File exports belong to the module that owns their data; live syncs get
  their own module. Reverses the PRD's "accounting software integration"
  out-of-scope line.
---

# ADR: Build what we do better, connect to the rest, files first

## TL;DR

For each admin job a school has, we either **build it** (we can do it better or cheaper for Hanne) or **connect to** the system the school already uses for it. Skoleoverblikket knows the school's students, parents, SFO and staff hours, so it sends that data out. It never collects money, pays wages or calculates tax. A connection starts as an **export file** in the format the other system imports. It becomes a **live sync** only when the file round trip is too hard for Hanne, or when enough schools use that system. First connection: skolepenge and SFO-betaling to the accounting system ([103](../../tasks/103-skolepenge-export.md)).

## Status

**Accepted**

## Context

- The product's promise is fewer disconnected tools ([VISION.md](../VISION.md)). Some admin jobs a friskole has are whole products of their own: bookkeeping and payment collection (e-conomic, Uniconta, Dinero, Betalingsservice), payroll (Danløn, Lessor, an administration office), grades and exams. We can't build them better or cheaper, and a school won't drop its accountant's system for us.
- Those systems still need data that only we keep up to date. Every month Hanne types who is enrolled, who is in SFO and who pays into the accounting system. Vikartimer and lejrskole hours have to go to payroll. That's double entry, and Hanne gets nothing in return for doing it.
- The PRD listed "Accounting software integration" as out of scope. That kept v1 small, but it leaves the monthly double entry in place.
- We have no customers yet, so we don't know which accounting or payroll systems friskoler actually use. A live API connection to the wrong system is wasted work, and each one has to be maintained when the vendor changes its API.
- Data going in (migration, importers from tools schools keep) is already decided in [switching-from-existing-systems](switching-from-existing-systems.md). This ADR covers data going out.

## Decision

1. **Build or connect.** We build a function when we can make it better or cheaper for Hanne. Otherwise we connect to the system the school already uses. We never rebuild that system's core: we never move money, never send Betalingsservice charges, never calculate pay, tax or pension.
2. **We are the source of people and hours.** Connections send data out of Skoleoverblikket: who is enrolled, who pays, who is in SFO, who worked which hours. The other system owns what happens next: invoices, payments, arrears, payslips. We don't read its data back, except where a task says so explicitly.
3. **Files first.** The first version of every connection is an export file in a format the target system imports, with a help article per system ("Sådan indlæser du skolepenge i e-conomic"). The file holds the same data for every system. Only the column layout, encoding and file type change per system.
4. **The Hanne test decides when a file isn't enough.** If Hanne can't do the round trip (download here, import there) from the help article alone, in a few minutes, without changing columns herself, the file isn't good enough for that system. Then we either fix the file or build a live sync. We also build a live sync when many schools use the same system and the file round trip is the step they complain about.
5. **The school turns it on.** A connection sends personal data about children and parents to a system the school chose and has its own data processing agreement with. Nothing is sent or set up by default. Live syncs send only to accounts the school connected itself.
6. **Candidates, in order:**

   | Job | Decision |
   |---|---|
   | Skolepenge and SFO-betaling | Connect: monthly charge file for the accounting system ([103](../../tasks/103-skolepenge-export.md)) |
   | Payroll | Connect, later: monthly hours per staff member (vikartimer, lejrskole, extra hours) as a file for the payroll system or administration office. No task until a school tells us which system it uses. |
   | Grades and exams | Neither. Student grading stays out of scope ([PRD.md](../PRD.md#out-of-scope)), and there is no system on the other side to send data to. |

7. **Pricing follows risk.** A file export is part of the module that owns its data (the skolepenge export is in the Parent module, since payers are parents). A live sync means more code, credentials for another system and more that can break, so it goes in its own paid module (**Integrationer**), not in a module the school already pays for.

## Consequences

### Positive

- **POS-001**: Removes the monthly double entry, so Hanne saves time from the first month of the trial.
- **POS-002**: The school keeps its accountant's system, so switching to us doesn't mean switching bookkeeping.
- **POS-003**: A file export needs no API keys, OAuth apps or vendor approval, and costs almost nothing to maintain. A new system usually means a new column layout and a help article, not new code paths.
- **POS-004**: Scope stays clear: anything that touches money, pay or tax is the other system's job, which keeps payment regulation, Betalingsservice creditor agreements and payroll law out of our product.

### Negative

- **NEG-001**: A file round trip is two steps instead of none, and the school can forget to do it. Accepted for v1. The Hanne test (decision 4) is where we switch to a live sync.
- **NEG-002**: Import formats in accounting systems are not always documented, and some systems can't import invoice lines from a file at all. Each target system needs checking before we promise it ([103](../../tasks/103-skolepenge-export.md) phase 0).
- **NEG-003**: Customer numbers differ between our data and the school's accounting system. The export has to carry the school's own debtor numbers, which Hanne may need to enter once.

## Alternatives Considered

### Build payment collection ourselves

- **ALT-001**: **Description**: Charge parents directly through Skoleoverblikket (Betalingsservice creditor agreement or card payments), with arrears and reminders.
- **ALT-002**: **Rejection Reason**: The money would still have to reach the school's books, so the accounting connection is needed anyway. It also adds payment regulation, arrears handling and reporting to Gældsstyrelsen, which we can't do better than the systems schools already use.

### Live API sync from the start

- **ALT-003**: **Description**: Connect to e-conomic, Uniconta and Dinero through their APIs right away.
- **ALT-004**: **Rejection Reason**: We don't know yet which systems our schools use. Three API connections means three OAuth setups and three vendor changelogs to follow before the first school has asked for any of them. A file tells us which system matters, at almost no cost.

### Keep integrations out of scope (the old PRD line)

- **ALT-005**: **Description**: Leave accounting and payroll to the school entirely.
- **ALT-006**: **Rejection Reason**: Leaves the monthly double entry in place, the opposite of the product's promise.

## Implementation Notes

- **IMP-001**: Each export is a service method that returns a file, owned by the feature whose data it exports (skolepenge export lives with skolepenge). There is no generic integration framework. Add an interface only for a live sync, as for any external system ([AGENTS.md](../../AGENTS.md)).
- **IMP-002**: An export lives on the page of the data it exports, not on a separate integrations page. Add an "Integrationer" settings page only once the first live sync needs account setup.
- **IMP-003**: Each target system gets a help article in `HelpArticles/` covering both sides of the round trip, with screens named as the other system names them. When the other system changes its screens, the article changes.
- **IMP-004**: Exports are admin only, and we log who downloaded what and when, never the contents. The file contains children's and parents' personal data: the help article tells Hanne to delete the file once it's imported.
- **IMP-005**: Public copy names other systems by product name only, never with their logos or a claim of partnership (as in [switching-from-existing-systems](switching-from-existing-systems.md) IMP-004).

## Related Decisions

- [switching-from-existing-systems](switching-from-existing-systems.md) — the same idea for data coming in.
- [ai-data-boundary](ai-data-boundary.md) — export files are personal data. Samples from schools follow the same rules as import samples.
- [stripe-checkout-billing](stripe-checkout-billing.md) — how schools pay us. Unrelated to how parents pay the school.

## References

- **REF-001**: Gældsstyrelsen, [Skolepenge og forældrebetaling for friskoler](https://gaeldst.dk/media/d0wpoq4s/skolepenge-og-foraeldrebetaling-for-friskoler-skolsfo.pdf): arrears go from the school to inddrivelse. That stays with the school and its accounting system.
- **REF-002**: e-conomic file imports are semicolon-separated CSV ([e-copedia, import/eksport](https://www.e-conomic.dk/support/artikler/importeksport)).
