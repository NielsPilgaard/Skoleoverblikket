---
title: 'Skolepenge og SFO-betaling til regnskabsprogrammet'
purpose: 'Scope the first outgoing connection: a monthly file of what each family owes for skolepenge and SFO, in a format the school''s accounting system imports.'
description: >-
  Hanne sets the school's prices once (skolepenge per klassetrin, SFO,
  søskenderabat, betalingsfri måneder) and marks who pays for each student.
  Every month she downloads one file with a line per family and charge and
  imports it in e-conomic, Uniconta or Dinero. Skoleoverblikket never collects
  money. Phase 0 checks what each system can import; phase 1 builds the
  prices, payers and the Skoleoverblikket standard file; phase 2 adds a
  per-system layout and help article for each system that passes the Hanne test.
status: 'Proposed'
---

# Skolepenge og SFO-betaling til regnskabsprogrammet

## TL;DR

Under [build-or-integrate](../docs/adr/build-or-integrate.md), the first outgoing connection. Hanne sets prices once (**Skolepenge** page: skolepenge per klassetrin, SFO per month, søskenderabat, betalingsfri måneder, friplads per student) and picks who pays for each student. On the 1st of each month she presses **Hent opkrævninger for januar** and gets one file: a line per payer and charge, with the debtor number from her accounting system. She imports it there, and the accounting system invoices and collects through Betalingsservice as it does today. We define our own file format now, since we have no customers to ask. Per-system layouts come after phase 0 has checked what each system can import.

## Context

- Today Hanne types the month's charges into the accounting system by hand, or keeps a spreadsheet next to it. We already know who is enrolled (`Student`, `Class`), who is in SFO (`Student.IsEnrolledInSfo`), and the parents with name, email and address (`Parent`).
- We don't know who pays, what anything costs, or the school's debtor numbers. All three are new data.
- Friskole prices usually depend on klassetrin (indskoling cheaper than udskoling, or the reverse), have a sibling discount for the 2nd and 3rd child, and charge 10 or 11 months a year (July, often also August, free). Some students have friplads (a full or partial reduction, funded through Fordelingssekretariatet). Separated parents often split the bill.
- We don't know which accounting system our schools use. e-conomic, Uniconta and Dinero are the likely ones for a school of ~300 students, plus Business Central through an administration office. e-conomic file imports are semicolon-separated CSV ([e-copedia](https://www.e-conomic.dk/support/artikler/importeksport)). Whether each system can import **invoice lines or subscriptions** from a file, and not only debtors, is unverified. That decides whether the file alone passes the Hanne test.

## Phase 0: what each system can import (agent, no code)

For e-conomic, Uniconta, Dinero and Business Central, find out from their public documentation and, if needed, a free trial account:

- [ ] Can it import **debtors** from a file? Which columns, encoding, separator, decimal and date format?
- [ ] Can it import **invoice drafts, invoice lines or subscription lines** from a file, and how does it then send them through Betalingsservice?
- [ ] If not, what is the closest thing: journal (kassekladde) import, a subscription module, a marketplace app, or only the API?
- [ ] Write the findings into this file as a table: system, debtors from file, charges from file, how, link. Then decide per system: **file** (passes the Hanne test), **file + manual step** (say which), or **needs live sync** (no task until a school uses it).

## Phase 1: prices, payers, the standard file

### What Hanne sees

**Skolepenge** page under **Administration**, admin only. Three parts, top to bottom:

1. **Priser** (once a year). Skolepenge per month per klassetrin range, entered as rows ("0.–5. klasse: 1.450 kr", "6.–9. klasse: 1.650 kr"), one row by default. SFO per month (one price). Søskenderabat: % off for the 2nd child and for the 3rd and later children, counted per payer: the oldest child pays full price. Betalingsfri måneder: tick boxes for the 12 months, July ticked by default. Varenummer (product number) per charge type, empty by default, for schools whose accounting system needs one.
2. **Betalere** (once per family, then when families change). A list of students by klasse with the chosen payer and the debtor number. Payer is one parent (default: the first parent) or **Del mellem forældrene** (50/50 between two parents). Debitornr. is per parent, typed or pasted once from the accounting system's debtor list. A **Friplads** field per student: % off skolepenge (0–100), SFO not affected. Students with no payer or no debitornr. are listed first in red, with a count.
3. **Månedens opkrævning**. Month picker (default: next month), a summary ("212 familier, 487.300 kr"), a list of changes since the last downloaded month (new students, students gone, payer changed, SFO started or stopped, amount changed), and **Hent opkrævninger for <måned>**. Downloading a month that was already downloaded asks first: "Januar blev hentet 1. januar af Hanne. Hent igen?"

### Rules

- A student is charged for a month if enrolled when the file is made. No proration; changes during the month show in next month's change list, where Hanne can handle them in the accounting system.
- Siblings are the students who share the same payer (or the same pair when split). The oldest by klassetrin pays full price, the next gets the 2nd-child discount, the rest the 3rd-child discount. Discount applies to skolepenge only, after friplads.
- Split payment: each of the two parents gets a line with half the amount, rounded so the two halves add up to the total (the first parent gets the extra øre).
- Betalingsfri months produce no lines. The month picker still shows them, with "Betalingsfri måned".
- Amounts are kroner with two decimals. No VAT (skolepenge are VAT-exempt). The accounting system's own VAT setup per product decides anything else.
- The file is generated from current data at download time. We store each download (month, who, when, total, the lines) so the change list and the "already downloaded" check work, and so Hanne can download the same month again unchanged.

### The Skoleoverblikket standard file

One ZIP named `skolepenge-2027-01.zip` with two files. Semicolon-separated, UTF-8 with BOM (Excel opens it correctly), decimal comma, dates `dd-mm-yyyy`, header row in Danish:

`debitorer.csv`, one row per payer in the month:

| Kolonne | Eksempel |
|---|---|
| Debitornr | 1042 |
| Navn | Mette Hansen |
| Adresse | Skolevej 3 |
| Postnr | 6000 |
| By | Kolding |
| Email | mette@example.dk |

`opkraevninger.csv`, one row per payer, student and charge:

| Kolonne | Eksempel |
|---|---|
| Debitornr | 1042 |
| Varenr | SKOLE (empty if not set) |
| Tekst | Skolepenge januar 2027, Emma (3.a) |
| Antal | 1 |
| Pris | 1305,00 |
| Periode | 01-01-2027 |
| Elev | Emma Hansen |
| Klasse | 3.a |
| Type | Skolepenge / SFO |

`Tekst` is what the parent sees on the invoice, so it carries the student's first name and klasse and never the discount reason (friplads is private).

### API

- `TuitionService` (new, sealed): owns `TuitionPrices` (one per tenant), `StudentPayer`, `ParentDebtorNumber` and `TuitionExport` (each download). Methods: `GetSettingsAsync`, `UpdatePricesAsync`, `SetPayerAsync`, `SetDebtorNumberAsync`, `SetFreePlaceAsync`, `GetMonthAsync(month)` (summary, lines, changes, warnings), `ExportMonthAsync(month, keycloakSubject)` returns the ZIP bytes and stores the download.
- Line calculation is a pure static function over (prices, students with klassetrin, payers, friplads, month), so the sibling, split and rounding rules are tested without a database.
- Controller `/api/v1/tuition/...`, `[Authorize(Roles = Roles.Admin)]` on every endpoint. Tenant data only through the query filter.
- Migration for the new tables (via `/add-migration`). Debtor numbers are unique per tenant.
- Removing a parent or student keeps past downloads intact (store names and amounts in the download, not foreign keys only).

### Tests

- Integration, through the endpoints: prices and payers saved, a month's lines for a family with three children (one in SFO, one with 50 % friplads, split payment), betalingsfri month gives no lines, re-download asks and gives the same file, a student added after download shows in the change list, another tenant's admin gets 404.
- The pure calculation: sibling order, discount after friplads, split rounding.
- e2e: Hanne sets one price, picks a payer, downloads the month, the file has the right number of lines.

### Help article

`HelpArticles/skolepenge.md`: setting prices, payers and debtor numbers, and downloading the month. It links to one article per system from phase 2.

## Phase 2: one layout and article per system

For each system phase 0 marked **file** or **file + manual step**, in the order schools ask:

- [ ] A layout option on **Månedens opkrævning** (**Format: Skoleoverblikket / e-conomic / Uniconta / Dinero**), remembered per school. Same data, that system's columns, encoding and file type.
- [ ] `HelpArticles/skolepenge-<system>.md`: the full round trip with that system's screen names.
- [ ] Try the round trip in a trial account of that system with seed-demo data, and check it passes the Hanne test ([ADR](../docs/adr/build-or-integrate.md) decision 4). If it doesn't, write a live-sync task instead.

## Out of scope

- Collecting money, Betalingsservice agreements, reminders, arrears, reporting to Gældsstyrelsen: the accounting system's job.
- One-off charges (lejrskole, skolefoto, materials). Possible later as extra lines on the same file.
- Reading payments back from the accounting system.
- Prices that differ per student beyond friplads.

## Open questions (Niels)

- [ ] Basis tier or a module add-on ([PRICING.md](../docs/PRICING.md))?
- [ ] Does a school charge SFO in the betalingsfri months (SFO is often open in July)? If yes, betalingsfri months should be set per charge type, not once.
- [ ] Is 50/50 enough, or do schools need other splits (for example one parent pays skolepenge, the other SFO)?
