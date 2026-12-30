---
title: 'Pricing'
description: >-
  Current billing model — Basis flat fee, optional module add-ons, monthly or
  yearly interval, 30-day trial. Reflects SubscriptionModulesController /
  Stripe config, not just the original pricing ADR.
status: 'Living'
purpose: Canonical reference for current pricing tiers, trial terms, and billing mechanics — the source of truth PRD.md and AGENTS.md summarize from.
---

# PRICING.md — Skoleoverblikket Pricing

## Model

Simple flat monthly-or-yearly fee per school for the Basis plan, plus optional paid modules a school can add on top. 30-day free trial with full Basis access. Self-serve billing via Stripe Checkout — see [docs/adr/stripe-checkout-billing.md](adr/stripe-checkout-billing.md).

Pricing is transparent and listed on the website. No sales calls, no hidden fees, no per-student pricing — see [docs/adr/school-based-pricing.md](adr/school-based-pricing.md).

---

## Basis (base plan)

All core features, billed monthly or yearly (interval switch is self-serve via the Stripe billing portal). Exact DKK price is configured in Stripe, not this repo — see [docs/DEPLOYMENT.md](DEPLOYMENT.md) `Stripe__PriceId`.

Included:

- Schema planner with conflict detection
- Whole-school schema import from Untis, repeatable (other timetabling tools as schools send samples)
- Time slot wizard and per-class overrides
- Staff management (teachers, aides, substitutes)
- Class and course management
- File explorer (linked to courses)
- Stats and reporting (hours per course, hours per teacher/aide)
- Printable weekly schemas (per class, per teacher, per room)
- Admin dashboard
- Links: the school's external links for parents, staff and board
- Staff invitation and onboarding
- Email notifications
- A storage quota (school-level, size TBD per current Stripe config)

Gratis flyttehjælp: we set up a switching school's schema and master data for free, during the trial too. See [switching-from-existing-systems](adr/switching-from-existing-systems.md) and [MIGRATION_HELP.md](MIGRATION_HELP.md).

## Modules (optional add-ons)

Additional capabilities are sold as opt-in modules on top of Basis, each billed on the same monthly/yearly interval as the base subscription (switching interval switches the whole subscription, base plan and modules together). The API enforces them (`ModuleAccessFilter`, see [AUTHORIZATION.md](AUTHORIZATION.md#paid-modules)); the frontend reads the active list from `SubscriptionModulesController` to hide what isn't bought. A trial has every module. Turning a module off blocks its users and makes its features read-only, but deletes nothing: turning it on again restores access, and only `SchoolRetentionJob` deletes data after cancellation.

| Module | Unlocks |
|---|---|
| Board module | Bestyrelse: board member accounts, board files, the board's overview and Stå mål med |
| Parent module | Parent portal: schema/calendar/ugeplan views, kontaktbog, beskeder, kontakt directory, fraværsregistrering, ferieindmelding — see [FEATURES.md](FEATURES.md) |

More modules may be added over time; check `ModulePriceIds` in Stripe config for the current list rather than assuming this table is exhaustive.

---

## AI use

AI features are included in Basis, with a monthly budget per school that covers what the calls cost us:

| School | Per calendar month |
|---|---|
| Paying | €10 |
| Trial or free access | €3 |

When the budget is used, AI features pause until the next month. A school that doesn't pay yet is told that a subscription gives more, with a link to Abonnement. Reading one old schedule costs under €0.01. The amounts are settings (`Llm__PaidMonthlyBudgetEur`, `Llm__FreeMonthlyBudgetEur`, see [DEPLOYMENT.md](DEPLOYMENT.md)). There is no higher limit for a single school yet. `LlmClient` picks the budget, so that is where one would be added.

## Trial

- **30-day free trial** with full Basis access.
- **Through a partner's link** (`/signup?ref=KODE&dage=60`) the partner picks the trial length for each school, from 30 days up to the partner's `MaxTrialDays`, set in the backoffice (default 180). The length is readable in the link, so a school could raise it, but never above that maximum. An unknown or inactive code gives the normal 30 days.
- No credit card required to start the trial.
- Trial converts to paid via Stripe Checkout at the end of the 30 days.
- Schools that don't convert become read-only (`SubscriptionAccessFilter` blocks writes). 90 days after the retention job first sees the ended trial, their data is deleted, with a warning 7 days before.
- **Free access**: from the backoffice a superadmin can give a school free Basis access through a chosen last day, or with no end date (`SuperAdminFreeAccessController`). It works like a paid Basis plan: writes are allowed, modules are not included (grant them separately as admin overrides). It can't be given while the school has a Stripe subscription that isn't canceled. A school that subscribes during dated free access is first charged when it ends, if that is at least two days away (deferral capped at 730 days); with less than two days left, checkout charges right away. For a canceled school, the 90-day data retention clock restarts when the free access ends.

## Payment

- Billing via Stripe Checkout, monthly or yearly interval.
- Auto-renew.
- Schools manage their subscription (interval switch, module add/remove, cancel) via the Stripe billing portal.
- All billing is self-serve — no manual invoicing, no MobilePay. See [docs/adr/stripe-checkout-billing.md](adr/stripe-checkout-billing.md).

## Notes

- Pricing is in DKK, targeting the Danish market only.
- No free tier — the 30-day trial replaces it. Free access (above) is a per-school decision by the operator, not a plan.
- Scandinavian expansion may require pricing adjustments (SEK, NOK) in the future.
- This doc previously described a hypothetical future "Skole+" flat second tier. That model was superseded by the module-add-on approach actually implemented (`SubscriptionModulesController`) — this doc now reflects that.
