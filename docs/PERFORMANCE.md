---
title: 'Performance'
description: >-
  Load-test results for the production VPS: target school, thresholds, numbers
  per run, where it starts to slow (the knee), and how many large schools one
  VPS carries.
status: 'Living'
purpose: Read before a VPS change, before signing a school over ~500 students, or when deciding whether a slow screen needs work.
---

# PERFORMANCE.md — Load-test results

**TL;DR**: At a realistic morning peak, prod answers well within the limits, and users won't notice any delay. The VPS stays comfortable at about 10 times one Storskolen-sized school's morning peak. It saturates (CPU ~90%) at about 20 times, and even then no read fails. That is one school's traffic turned up, not many schools at once, and successful writes haven't been measured yet. The first screens to slow down are the two dashboards (`/stats/dashboard` and `/stats/my-dashboard`).

How to run a test: the [load-test skill](../.claude/skills/load-test/SKILL.md). Scenario and decisions: [task 80](../tasks/80-local-load-testing.md).

## Setup

- **Target school**: Storskolen, with 800 students, ~1,300 parents and 100 staff ([task 80](../tasks/80-local-load-testing.md#target-school-storskolen)). Prod runs also seed 5 typical schools, so the tenant filter has to pick one school out of several.
- **Scenario**: `morning` ([loadtest/morning.js](../loadtest/morning.js)), with up to 504 virtual users: staff, 30% of the parents, and 3 admins. It ramps up for 2 minutes and then holds. `-Intensity N` makes every person N times as busy, so intensity 20 sends about as many requests as 20 Storskolen-sized schools at their morning peak. All of them come from one school's logins and hit one school's data.
- **VPS**: 4 vCPU and 8 GB RAM, shared by the API, Postgres, Keycloak and the backup agent.
- **k6** runs from a laptop in Denmark, so every number includes the real network and TLS.

## Thresholds

These are hard limits from task 80. k6 fails the run when one is crossed.

| Metric | Good | Look closer | Fails |
|---|---|---|---|
| p95 reads | under 150 ms | 150–300 ms | over 300 ms |
| p95 writes | under 150 ms | 150–500 ms | over 500 ms |
| Failed requests | 0 | — | 0.1% or more |
| 5xx responses | 0 | — | any |

## Production runs

The numbers come from k6 and count every request the run made.

| Test id | Load | Req/s | p95 reads | p95 writes | p95 / p99 all | Failed | 5xx | VPS CPU | Result |
|---|---|---|---|---|---|---|---|---|---|
| `prod-morning-storskolen-20261220-2327` | about half of the run below | 116 | — | — | 88 / 133 ms | 0% | 0 | ~60% | Pass |
| `prod-morning-storskolen-20261222-2323` | intensity 20 | 228 | 217 ms | 136 ms | 216 / — ms | 0% | 0 | ~90% | Pass, reads in "look closer" |

Three runs on 20 Dec (22:13, 22:30 and 22:46) were stopped early by 5xx errors that came from deploys made during the runs, so they say nothing about capacity. The 22:00 run that day had little load (16 req/s) and passed, with a p95 of 84 ms. The 20 Dec reports didn't record reads and writes separately.

**Both runs were on days without school**: 20 Dec was a Sunday, and 22 Dec was in the generated schools' juleferie. That limits what they show:

- The scenario's only write is a parent reporting fravær. The API rejects it with a 400 when there is no school that day, and k6 counts a 4xx on a write as expected. The 136 ms p95 is the time to reject a report, not to save one, and "Failed 0%" doesn't show that any write succeeded.
- Today's schedule on Min oversigt is empty on such days, so `/stats/my-dashboard` may cost more on a school day.

### The slowest routes, measured on the server

This is p95 from the API's HttpLogging durations in Loki, so it leaves out the network.

| Route | 116 req/s (20 Dec) | 228 req/s (22 Dec) | Screen |
|---|---|---|---|
| `/api/v1/stats/dashboard` | 177 ms | **585 ms** | Admin dashboard |
| `/api/v1/stats/my-dashboard` | 105 ms | **434 ms** | Min oversigt (staff) |
| `/api/v1/substitutions/mine` | 55 ms | 230 ms | Vikartimer |
| `/api/v1/classes/{id}/schedule` | 55 ms | 227 ms | Klasseskema (parents) |
| `/api/v1/staff/{id}/schedule` | — | 196 ms | Mit skema |
| `/api/v1/classes/{id}/week-plan` | — | 159 ms | Ugeplan |
| Everything else (`/me`, fravær, inbox) | — | 50–170 ms | |

When the load doubles, every route gets 3 to 4 times slower, and the CPU goes from ~60% to ~90%. That points to a shared CPU limit, not one slow query. The knee lies between 116 and 228 req/s. The two dashboard routes are the most expensive, so they slow down first.

## Would users feel it?

- **At a realistic peak: no.** One school at its morning peak sends about 11 req/s. At 116 req/s, ten times that, the slowest route took 177 ms on the server, and the whole run had a p95 under 100 ms. Screens feel instant.
- **At 20 schools peaking at once: some.** Most screens still fill in under 0.3 s. Min oversigt and the admin dashboard are the first screen people see after they log in, and they take about 0.45–0.6 s at the p95. The page also needs time to render and fetch its other data, so that is a short wait people notice, but no failure.
- **Capacity**: extrapolated from one school's traffic, one VPS has room for about 10 Storskolen-sized schools peaking at the same moment, or many more typical friskoler of ~300 students. Past about 20, it saturates. Real schools don't all peak in the same minute, which makes the estimate cautious. But many schools also mean more logins and more data in use at once, which these runs didn't test, so treat it as a rough guide. These are the task 80 peak estimates, and they should be checked again once real schools generate traffic.

## Follow-ups

Planned in [task 104](../tasks/104-more-schools-per-vps.md).

- Make `/stats/dashboard` and `/stats/my-dashboard` cheaper (fewer queries, or a short cache). They cost the most CPU per request and slow down first.
- Push the load to intensity 30 or 40 to find where it starts to fail, and send the k6 metrics to Grafana (`loadtest/.env`), so each endpoint's p95 is recorded per run.
- Don't deploy during a load test. That is what spoiled three runs on 20 Dec.
