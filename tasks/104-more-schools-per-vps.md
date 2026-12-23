---
title: 'More schools per VPS'
purpose: 'Raise how many schools one VPS carries comfortably, with caching and cheaper queries instead of more servers.'
description: >-
  The 22 Dec prod load test hit ~90% CPU at 228 req/s, about 20
  Storskolen-sized morning peaks at once, and every route got 3–4× slower.
  The two dashboards cost the most. Cache them per tenant/user for a short
  time with the existing TenantCache (FusionCache), cut their query count,
  then do the same for the next hottest reads, and re-measure at intensity 20
  and 40. No Redis, no second server, no read replica.
status: 'Ready'
---

# More schools per VPS

## TL;DR

- Today one VPS (4 vCPU, 8 GB, shared with Postgres and Keycloak) carries ~10 Storskolen-sized schools peaking at once with headroom, and saturates at ~20, extrapolated from one school's traffic. Numbers and their limits: [PERFORMANCE.md](../docs/PERFORMANCE.md).
- The CPU is the shared bottleneck, so every request we make cheaper speeds up all the others.
- Start with caching: `/stats/dashboard` (585 ms p95 at 228 req/s, ~15 queries) and `/stats/my-dashboard` (434 ms, ~8 queries) are the first screen after login and the most expensive routes.
- Then the next hottest reads, then re-measure. Goal: intensity 20 with p95 reads under 150 ms and CPU under ~70%, so ~2× today's comfortable capacity.
- Size M. Owner: Agent (Niels runs the prod load test, or asks an agent to).

## Out of scope

Keep it simple. Don't add Redis or another cache server, a second API instance, a read replica, a CDN for the API, or background precomputation jobs. One API process means the in-memory cache is the whole cache. Revisit only if the steps below don't reach the goal.

## Phase 1: cache and trim the dashboards

- [ ] Measure first: run the morning scenario locally at intensity 20 and note the query count and duration of both routes in the Aspire dashboard (see [/load-test](../.claude/skills/load-test/SKILL.md)).
- [ ] `/stats/dashboard`: split the response into slow-changing counts (classes, staff, courses, rooms, schemas, schema slots, coverage gaps) and live counts (pending absence, missing attendance, uncovered lessons, unread). Cache the slow part per tenant for ~60 s through `TenantCache` in [Cache/](../api/Skoleoverblikket.Api/Cache/). Keep the live part uncached at first, but fold its counts into fewer queries where possible.
- [ ] `/stats/my-dashboard`: cache the per-person schedule part (my slots and their cover) per tenant and staff member for ~60 s. Unread counts and pending requests stay live.
- [ ] Decide per number whether 60 s stale is acceptable to Hanne. A count she just changed herself (she created a class) must not look stale: either remove that entry on write, or leave that number uncached.
- [ ] Move the logic out of [StatsController.cs](../api/Skoleoverblikket.Api/Controllers/StatsController.cs) into a `DashboardService` in the same PR, per AGENTS.md.
- [ ] Integration tests: the cached numbers are per tenant (two schools never see each other's counts), and a write that should show at once does.

## Phase 2: the next hottest reads

From the 22 Dec run: `/substitutions/mine` 230 ms, `/classes/{id}/schedule` 227 ms, `/staff/{id}/schedule` 196 ms, `/classes/{id}/week-plan` 159 ms.

- [ ] Check each for N+1 queries, missing indexes and `Include` chains that load more than the response needs. Fix with projections and indexes before caching.
- [ ] Cache a schedule only if it is still expensive after that, and then drop the entry when that schema or the class's substitutions change.

## Phase 3: re-measure and record

- [ ] Add `loadtest/.env`, so k6 sends per-endpoint metrics to Grafana.
- [ ] Spread the load over several schools. Today every request comes from one school, so it keeps hitting the same warm cache entries and would make the caching look better than it is. The typical schools only have admin logins, so the seed tool must give them staff and parent logins too.
- [ ] Count the fravær reports that return 2xx. Today k6 accepts any 4xx on a write.
- [ ] Prod run at intensity 20, then 40, on the evening of a school day (after 18:00, not a weekend or ferie, or the API rejects every fravær report), with no deploy during the run ([/load-test](../.claude/skills/load-test/SKILL.md)).
- [ ] Update [PERFORMANCE.md](../docs/PERFORMANCE.md): new rows, new schools-per-VPS estimate.
- [ ] If CPU is still the limit, look at the Postgres and Keycloak settings (shared_buffers, connection pool size, Keycloak heap) before anything bigger.

## Done when

At intensity 20 on prod: reads p95 under 150 ms, writes p95 under 300 ms, CPU under ~70%, zero errors, measured on a school day with several schools and with the fravær reports returning 2xx, and PERFORMANCE.md updated.
