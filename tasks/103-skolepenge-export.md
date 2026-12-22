---
title: 'Skolepenge og SFO-betaling til regnskabsprogrammet'
purpose: 'Scope the first outgoing connection: a monthly file of what each family owes for skolepenge and SFO, in a format the school''s accounting system imports.'
description: >-
  Part of the Parent module. Hanne sets the school's prices once (skolepenge
  per klassetrin, SFO, søskenderabat, betalingsfri måneder) and who pays for
  each student, with every split separated parents need.
  Every month she downloads one file with a line per family and charge and
  imports it in e-conomic, Uniconta or Dinero. Skoleoverblikket never collects
  money. Phase 0 checks what each system can import; phase 1 builds the
  prices, payers and the Skoleoverblikket standard file; phase 2 adds a
  per-system layout and help article for each system that passes the Hanne test.
status: 'Proposed'
---

# Skolepenge og SFO-betaling til regnskabsprogrammet

## TL;DR

Under [build-or-integrate](../docs/adr/build-or-integrate.md), the first outgoing connection. Hanne sets prices once (**Skolepenge** page: skolepenge per klassetrin, SFO per month, søskenderabat, betalingsfri måneder, friplads per student) and picks who pays what for each student: one payer, a split in percent, one parent for skolepenge and the other for SFO, or any mix, and also payers who aren't parents, such as a kommune. SFO is charged by SFO enrollment, not the skolepenge betalingsfri months. Part of the Parent module. On the 1st of each month she presses **Hent opkrævninger for januar** and gets one file: a line per payer and charge, with the debtor number from her accounting system. She imports it there, and the accounting system invoices and collects through Betalingsservice as it does today. We define our own file format now, since we have no customers to ask. Per-system layouts come after phase 0 has checked what each system can import.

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

1. **Priser** (once a year). Skolepenge per month per klassetrin range, entered as rows ("0.–5. klasse: 1.450 kr", "6.–9. klasse: 1.650 kr"), one row by default. SFO per month (one price). Søskenderabat: % off for the 2nd child and for the 3rd and later children. Betalingsfri måneder for skolepenge: tick boxes for the 12 months, July ticked by default (SFO has its own rule, below). **SFO i sommerferien**: **Som resten af året** (default) or **Pr. uge efter ferieindmeldingen**, with a price per week. Varenummer (product number) per charge type, empty by default, for schools whose accounting system needs one.
2. **Betalere** (once per family, then when families change). A list of students by klasse showing who pays what. Students with no payer or a payer without debitornr. are listed first in red, with a count. Per student, Hanne picks one of four choices, each a single form:
   - **Én betaler** (default: the first parent).
   - **Delt i procent**: two payers and a split, 50/50 filled in, any whole percent (60/40, 70/30).
   - **Skolepenge og SFO hver for sig**: one payer for skolepenge, another for SFO.
   - **Selv vælge**: per charge type (skolepenge, SFO), one or two payers with percentages. The three choices above are shortcuts for this, so a family that fits none of them (one parent pays SFO, skolepenge split 50/50) is still covered.

   A payer is one of the student's parents, or an **Anden betaler** with no login: a bonus parent, a grandparent, or the kommune for a placed child (name, address, email). **Debitornr.** is per payer, typed or pasted once from the accounting system's debtor list. **Friplads** per student: % off skolepenge (0–100), SFO not affected. **Søskenderabat** per student: **Automatisk** (default), **Ingen**, or **Tæl som 2. barn** / **3. barn**, for families the automatic rule gets wrong.
3. **Månedens opkrævning**. Month picker (default: next month), a summary ("212 familier, 487.300 kr"), a list of changes since the last downloaded month (new students, students gone, payer changed, SFO started or stopped, amount changed), and **Hent opkrævninger for <måned>**. Downloading a month that was already downloaded asks first: "Januar blev hentet 1. januar af Hanne. Hent igen?"

### Rules

- A student is charged skolepenge for a month if enrolled when the file is made. No proration; changes during the month show in next month's change list, where Hanne can handle them in the accounting system.
- Per student and charge, in this order: price, then friplads, then søskenderabat (skolepenge only), then the split. Each payer pays their share of the discounted price.
- Siblings (automatic): students who share at least one parent in the system, so half-siblings in two households count too (decided, not per household). The oldest by klassetrin pays full price, the next gets the 2nd-child discount, the rest the 3rd-child discount. The per-student override replaces this for that student.
- Split: each payer gets their own line with their percentage, rounded to øre. The largest share takes the remainder, so the lines add up to the total. Shares per charge type must add up to 100 %, or the form doesn't save.
- A payer change applies from the first month not yet downloaded.
- Betalingsfri months produce no skolepenge lines. The month picker still shows them, with "Betalingsfri måned for skolepenge".
- SFO is charged for each month the student is enrolled in SFO, whatever the skolepenge months. Today SFO enrollment is on/off (`Student.IsEnrolledInSfo`). Add **Indmeldt i SFO fra** and **Udmeldt fra** (first of a month), so a family that takes its child out of SFO for July pays no SFO for July. `IsEnrolledInSfo` stays, kept in step by the same service, so SFO features that read it don't change.
- With **Pr. uge efter ferieindmeldingen**: the summer window is the ferieindmelding window that covers all of July. Months entirely inside it (normally July) get no monthly SFO line. Instead, an enrolled SFO child gets one line at the weekly price for each week starting in those months in which the parents registered at least one SFO day. These lines go on the file for the first such month, so the registration deadline must be before the 1st; if the window is still open when Hanne downloads, the page warns her. Months only partly inside the window (late June, early August) keep their monthly price. Other holidays always follow the monthly rule. This follows the existing rule that SFO holidays come from ferieindmelding, not from the school's Ferie days.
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

- Part of the **Parent module** ([PRICING.md](../docs/PRICING.md)): payers are parents, so without it there's nothing to export. Endpoints use `ModuleAccessFilter`, the page is hidden without the module. A live sync later would be its own module ([ADR](../docs/adr/build-or-integrate.md) decision 7).
- `TuitionService` (new, sealed): owns `TuitionPrices` (one per tenant), `Payer` (a parent or another payer, with debtor number), `PayerShare` (student, charge type, payer, percent) and `TuitionExport` (each download). SFO enrollment dates belong to whichever service owns `IsEnrolledInSfo` today. Methods: `GetSettingsAsync`, `UpdatePricesAsync`, `SetPayerSharesAsync`, `CreateOtherPayerAsync`, `SetDebtorNumberAsync`, `SetFreePlaceAsync`, `SetSiblingOverrideAsync`, `GetMonthAsync(month)` (summary, lines, changes, warnings), `ExportMonthAsync(month, keycloakSubject)` returns the ZIP bytes and stores the download.
- Line calculation is a pure static function over (prices, students with klassetrin, payers, friplads, month), so the sibling, split, rounding and SFO-month rules are tested without a database.
- Controller `/api/v1/tuition/...`, `[Authorize(Roles = Roles.Admin)]` on every endpoint. Tenant data only through the query filter.
- Migration for the new tables (via `/add-migration`). Debtor numbers are unique per tenant.
- Removing a parent or student keeps past downloads intact (store names and amounts in the download, not foreign keys only).

### Tests

- Integration, through the endpoints: prices and payers saved, a month's lines for a family with three children (one in SFO, one with 50 % friplads, skolepenge split 60/40, SFO paid by one parent), half-siblings in two households, a kommune as payer, shares that don't add up to 100 % are refused, betalingsfri month gives no skolepenge lines but SFO lines for enrolled children, a child taken out of SFO for July gets no SFO line, the weekly summer rule (a child registered for 2 of 4 July weeks gets 2 weekly lines and no monthly line), re-download asks and gives the same file, a student added after download shows in the change list, another tenant's admin gets 404.
- The pure calculation: sibling order and overrides, discount after friplads, split rounding, SFO months.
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

## Decided (Niels, 2026-12-22)

- **Parent module**, not Basis: payers are parents. A plain file export stays inside the module. A live sync, with more code and more risk, gets its own module.
- **All split options from day one**: separated parents need them before the first invoice, not after.
- **SFO doesn't follow the skolepenge betalingsfri months**: it follows SFO enrollment, and in the summer holiday, if the school picks it, a weekly price per week registered in the ferieindmelding. Other holidays: no weekly option.
- **Siblings share a parent**, not a household.
