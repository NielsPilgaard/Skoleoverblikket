---
title: 'Keep the agreement acceptance after a school is deleted'
purpose: 'Make section 10 of the databehandleraftale hold: we keep proof of who accepted the agreement.'
description: >-
  The databehandleraftale says we keep the school's name, CVR number and who
  accepted the agreement, as our own documentation. School deletion removes
  them with the rest of the school's rows. Copy them to a small archive outside
  the school's data first, with a time limit. Decided 2026-12-26.
status: 'Ready'
---

# Keep the agreement acceptance after a school is deleted

## TL;DR

When a school is deleted, copy its rows in `DataProcessingAgreementAcceptances` to an archive table that isn't tied to a school, in the same transaction. Delete each archived row after 3 years. No screen.

## Context

- Section 10 of the [databehandleraftale](../site/src/pages/databehandleraftale.astro) says we keep the school's name, CVR number and who accepted the agreement, as an independent controller, for as long as we need it as documentation.
- `SchoolDeletionService` deletes every tenant-scoped row, acceptances included. `SchoolDeletionRecord` keeps only the school's name and dates, for 14 days.
- Found in the review of PR #248.

## How long: 3 years after the deletion

Checked 2026-12-26 against the law text. Not reviewed by a lawyer.

- **Why 3 years:** claims under the agreement normally lapse after 3 years ([forældelsesloven § 3, stk. 1](https://danskelove.dk/for%C3%A6ldelsesloven/3)). A party that didn't know about its claim can have up to 10 years (stk. 2 and 3). That is rare, and doesn't justify keeping a person's name that long for every school.
- **Why not 5:** breaches of the data protection rules lapse after 5 years ([databeskyttelsesloven § 41, stk. 7](https://danskelove.dk/databeskyttelsesloven/41)), but Datatilsynet has rejected keeping proof for 5 years on that ground alone ([SmartResponse, 2020-431-0075](https://www.datatilsynet.dk/afgoerelser/afgoerelser/2022/sep/smartresponses-behandling-af-personoplysninger-i-forbindelse-med-udbud-af-internetkonkurrencer)). That case was about marketing consent, not contracts, but the same principle of storage limitation applies.
- **Keep little:** the acceptor's name is enough to show who accepted, so leave out their email.
- **In a dispute**, or when one is likely, keep that school's row until it is settled.

## Do

- [ ] An archive entity that isn't `ITenantScoped`: school id and name, version, legal name, CVR number, the acceptor's name, when it was accepted, and when the school was deleted. Leave out the email and the login's subject.
- [ ] `DataProcessingAgreementService` owns the archive. `SchoolDeletionService` calls it inside the deletion transaction.
- [ ] `SchoolRetentionJob` deletes archived rows 3 years after the deletion, except a row marked as part of a dispute.
- [ ] State the 3 years and the legal basis (legitimate interest) in the privatlivspolitik, where we are the controller.
- [ ] Extend `SchoolRetentionTests`: the acceptance is kept after a deletion, other schools are untouched, and the row is gone after the time limit.

## Out of scope

- A backoffice screen. Look it up in the database if it is ever needed.
