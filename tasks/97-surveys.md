---
title: 'Spørgeskemaer til forældre og medarbejdere'
purpose: 'Scope simple surveys (forældretilfredshed, medarbejdertrivsel, "hvem kommer til sommerfesten") sent to a chosen audience, with anonymous or named answers and a result summary.'
description: >-
  Admin builds a short survey (single choice, multiple choice, scale, free
  text), sends it to parents of chosen klasser, staff or the board, and sees
  totals per question plus an Excel export. Anonymous mode keeps no link
  between answer and person. Flagged for planning: may not fit the product.
  Found in the Lectio comparison 2026-12-22.
status: 'Proposed'
---

# Spørgeskemaer

## TL;DR

**Flagged for planning: does this belong in Skoleoverblikket?** Lectio has surveys and course evaluations. Our schools use Google Forms, SurveyXact or paper for forældretilfredshed, trivsel and "who brings cake". A built-in survey would reach the right parents without a mailing list and keep answers in the EU. But it's a generic tool, the national trivselsmåling for folkeskoler is a separate system, and a form builder grows quickly. Decide in planning whether to build it, and how small.

## Arguments to weigh

For:
- The audience is already in the product: parents per klasse, staff, board ([Links](../docs/FEATURES.md) and Beskeder already pick audiences this way).
- Free tools put children's and parents' data with US vendors, against [our EU-first stance](../docs/PRD.md).
- Friskoler must evaluate their teaching (Friskoleloven §1b, selvevaluering). A parent survey is a common part of it.

Against:
- Not schedule or admin core; Hanne wouldn't save much time over Google Forms.
- Anonymous surveys at a 300-student school are rarely truly anonymous in small groups; needs a minimum group size before results show.
- Student trivsel surveys need student logins ([20](20-student-module.md)).

## Proposed scope (if built)

- `Survey` (title, intro, audience, anonymous yes/no, closes at) with questions: single choice, multiple choice, 1–5 scale, free text. Max ~15 questions.
- Audience: parents of chosen klasser (one answer per parent, or per child, decided per survey), staff, board.
- Send creates a notification and email with a link; reminder **Påmind dem der ikke har svaret** (named surveys only).
- Results: counts per option, average for scales, free text listed. Anonymous: while open, only the count ("23 af 80 har svaret") shows. Results and export appear when the survey closes, only if at least 5 answered, and never change after that. Live totals would let an admin compare before and after one known person answers. No per-person data stored, only "has answered" to stop double answers.
- Excel export (`ExcelReportBuilder`).
- Owned by a new `SurveyService`.

## Out of scope

- Logic jumps, page breaks, file uploads in answers.
- Student surveys (needs [20](20-student-module.md)).
- Benchmarking across schools.

## Open questions

- Is it a paid module or part of Basis ([PRICING.md](../docs/PRICING.md))?
- Do pilot schools actually want it, or is "send a Google Forms link in Beskeder" good enough?
- Ties to [37 Skole-hjem-samtaler](37-parent-teacher-signup.md): "hvem kommer" sign-ups might be a better fit there.
