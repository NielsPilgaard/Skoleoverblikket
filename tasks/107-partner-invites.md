---
title: 'Partner invites and commission'
purpose: 'Scope invite links, a partner role and commission tracking for people who sell Skoleoverblikket for us.'
description: >-
  A sales partner shows a QR code or shares a link, and the school signs itself
  up with a longer trial. The school is tied to the partner, who gets a login
  that sees only their own schools and what they have earned. Commission comes
  from paid Stripe invoices for a fixed number of months. Requested 2026-12-25.
status: 'Built, waiting for merge'
---

# Partner invites and commission

## TL;DR

A partner meets a school, opens **Mine skoler** on their phone and shows a QR code. The school signs up through it, gets a longer trial with every module, and is recorded as that partner's school. The partner's login has its own `partner` role: it sees their schools' status and their commission, never school data. We pay out by hand from a monthly total.

**This repo is public.** The partner's name, commission rate and contract terms are data entered in the backoffice. Never put them in code, seeds, tests, docs, commits or PRs. Tests use made-up values.

## Status

**Built 2026-12-26**, all three phases (branch `feat/107-partner-invites`, on top of 89). Left (Niels):

- Review the migration and set the `migration-reviewed` label.
- Add `charge.refunded` to the Stripe webhook endpoint in production, or refunds won't lower the commission.
- Decide the wording in handelsbetingelserne (from 89): they promise a trial of 30 days, but a partner's schools get longer. Suggestion: "gratis i 30 dage, eller længere hvis det stod ved oprettelsen, uden kreditkort".
- Create the partner in the backoffice and send the invitation.

Changed 2026-12-26 after Niels tried it. Where the scope below differs, this applies:

- **Trial length**: the partner picks it for each school, from 30 days up to a maximum per partner (`MaxTrialDays`, default 180). It is in the link (`&dage=60`), so links already shared keep their length. A school could edit the link, but the server never gives more than the maximum.
- **What a school can see**: the partner lands on **Invitér en skole**, taps a length and shows a page with only the QR code. Schools and commission are on **Mine skoler**.
- **Signup**: one field searches the CVR register by name or number, through apicvr.dk instead of cvrapi.dk, which returned a single match and allowed 50 lookups a day.

Choices made while building:

- **VAT**: our prices include 25 % VAT, and we don't ask Stripe to split it out. Commission is on the amount paid divided by 1.25, or on Stripe's own amount without tax if it ever reports one.
- **Credit**: commission is on what was actually paid. Credit from switching between monthly and yearly was counted when it was first paid.
- **Period**: `Subscription.FirstPaidAt` records every school's first paid invoice. A partner set later gets what is left of the period, not a new one.
- **Changing or removing a partner** ends the referral and never deletes it. Earned commission stays with the partner who earned it.
- **Status**: free access shows as Prøveperiode, because the school doesn't pay. Past due shows as Betaler while Stripe retries the card.
- **Email** is locked once the partner has a login, and the **code** can never change.
- Chargebacks (disputes) don't lower the commission. Correct them in the payout.

## Context

- Signup: `SignupPage` (`/signup`) → `TenantsController.Create` → `SchoolSignupService.CreateAsync`, anonymous and rate limited.
- Trial length: `SubscriptionService.TrialDays = 30`, applied in `GetOrCreateAsync`, which creates the subscription the first time it is needed. A trial already includes every module.
- [Free access](../docs/PRICING.md#trial) doesn't fit: it excludes modules. Use a longer `TrialEnd`.
- `superadmin` can delete schools and reset two-factor, so a partner must never have it.
- `SchoolRolesClaimsTransformer` drops role claims from the token and returns early for a login without a `tenant_id`. A partner login has no school, so it needs a lookup there.
- `HandleInvoicePaymentSucceededAsync` handles paid invoices but stores no amounts.

## Decided

- Partners get their own role, not superadmin.
- Commission is a share of what the school pays, for 24 months. Rate and months are set per partner.
- The partner decides how long the trial is (see Changed above).
- If the partnership ends, commission on schools already landed runs to the end of their period. Deactivating a partner only stops new referrals and the login.

## Proposed scope

### Data, owned by a new `PartnerService`

None of these are tenant data, so they have no tenant query filter, like `Subscription`.

- `Partner`: name, email, `KeycloakSubject`, unique `Code`, `TrialDays` (default 90), `CommissionPercent`, `CommissionMonths` (default 24), `IsActive`.
- `PartnerReferral`: partner, school id, school name, signup date, and a **copy** of the percent and months, so changing a partner's terms never changes earlier deals. One per school.
- `PartnerCommission`: referral, Stripe invoice id (unique, because Stripe resends webhooks), paid date, amount excluding VAT, commission. Amounts are in øre.

Referrals and commissions are bookkeeping, so they stay when `SchoolDeletionService` deletes the school. They hold the school's name and amounts, no personal data about its people.

### Phase 1: invite link and referrer

- The link is `/signup?ref=KODE`. `CreateTenantRequest` gets an optional `ReferralCode`. An active code creates the referral and sets `TrialEnd` from the partner's `TrialDays`. An unknown or inactive code never blocks signup: the school gets the normal 30 days.
- `SignupPage` shows the real trial length. It gets it from an anonymous, rate limited endpoint that returns only the number of days, and 30 for an unknown code.
- Backoffice, superadmin only: create, edit and deactivate partners, and set, change or remove the partner on a school (for schools that signed up without the link). Setting it by hand doesn't change the trial.

### Phase 2: partner login

- `partner` role from the `Partner` row matching the token's `sub`, only for logins without a school. An inactive partner has no role.
- The superadmin invites the partner by email. The partner chooses their own password, as in the existing invitation flows.
- **Mine skoler**, phone first: QR code, **Del link** (the phone's own share menu) and the list of schools with signup date, status (Prøveperiode, Betaler, Stoppet) and trial end.
- `GET /api/v1/partner/schools` takes the partner from the login, never from a parameter. It returns no contact details and nothing from inside the school.
- We send no invitation emails to schools: unsolicited marketing email needs prior consent in Denmark. The partner shares the link personally.

### Phase 3: commission

- A paid invoice for a referred school adds a `PartnerCommission`. A 0 kr invoice adds nothing.
- The period starts at the school's **first paid invoice**, not at signup, so a long trial costs the partner nothing. An invoice counts when it is paid less than `CommissionMonths` after that. A school paying yearly therefore counts twice in 24 months.
- A refund adds a negative row. This needs a Stripe refund event we don't handle today.
- Mine skoler shows commission per month and in total. The backoffice shows the same per partner, for the payout.
- If a partner is set on a school that already pays, only later invoices count.

## Tests

- Signup with a valid, unknown and inactive code: trial length and referral.
- Partner A can't see partner B's schools. A partner gets 403 on backoffice and school endpoints, and a school admin gets 403 on partner endpoints. `EndpointAuthorizationTests` covers the new endpoints.
- Commission: same webhook twice, 0 kr invoice, last invoice inside and first outside the period, refund, terms changed after signup.
- The referral and commissions survive school deletion.
- E2e: sign up through a partner link and see the longer trial.

## Docs in the same PR

[AUTHORIZATION.md](../docs/AUTHORIZATION.md) (role and endpoints), [PRICING.md](../docs/PRICING.md) (trial length through a partner), [FEATURES.md](../docs/FEATURES.md), [DEPLOYMENT.md](../docs/DEPLOYMENT.md) if the Stripe webhook needs a new event.

## Out of scope

- Automatic payouts, invoices or tax reporting for partners.
- Tracking cookies and attribution through the marketing site. If a school signs up without the link, the superadmin sets the partner.
- Partner access to a school's data. A school that wants the partner's help can invite them as staff with a separate email.
