---
name: load-test
description: "Seed realistic schools on the local stack, log in as any admin, lærer or forælder, put the stack under load with k6 and read the results (k6, Aspire dashboard, Grafana load-test dashboard). USE THIS SKILL when the user says 'load test', 'seed a big school', 'seed demo schools', 'storskolen', 'how does it feel under load', 'is it fast enough', 'performance', 'p95', 'k6', 'loadtest', or wants a realistic school with real logins. Local Aspire stack only, never prod."
---

# Load test

Task 80 ([tasks/80-local-load-testing.md](../../../tasks/80-local-load-testing.md)). Four parts: seed schools, log in yourself, generate load, read the numbers. Everything runs against the local Aspire stack. Nothing here may point at production.

## 1. Seed

Start one of these resources in the Aspire dashboard (they have explicit start, so ▶ on the row):

| Resource | Creates | Time |
|---|---|---|
| `seed-demo` | Lærkely Friskole (100 students) and Hyldebakkeskolen (300). Every admin, lærer and forælder has a login. Files are uploaded to Silo. | ~30 s |
| `seed-load` | Storskolen (800 students, every login) and Typeskole 01–20 (300 each, admin login only) | ~2 min |
| `seed-reset` | Deletes every school the tool made, and their logins and files. Debugskolen and e2e schools stay. | ~1 min |

A re-run deletes the schools it's about to create, then builds them again. The data is the same every time: the same names, logins and timetables.

Every login's password is `Skole-demo-2026`. Each school's logins are written to `loadtest/.logins/<slug>.json` (gitignored), in the shape `{ name, password, admins[], staff[], parents[] }`. The slugs are `storskolen`, `hyldebakkeskolen`, `laerkely-friskole` and `typeskole-01`…`typeskole-20`.

If the seed resources are missing from the dashboard, the AppHost was started before they existed. Restart it.

## 2. Log in yourself

Open http://localhost:5173 and use a private window per role, so the sessions don't mix. Pick people from the login file:

```sh
jq -r '"admin:   " + .admins[0], "lærer:   " + .staff[0], "forælder: " + .parents[0]' loadtest/.logins/storskolen.json
```

What to try while a load runs, the daily work of the four personas ([docs/PERSONAS.md](../../../docs/PERSONAS.md)):

- **Hanne (admin)**: open and edit a class's schema (each drop runs the conflict check over the whole school), vikardækning, today's fravær, and a message to all parents.
- **Thomas (lærer)**: Min oversigt, his schedule, writing a week of ugeplan.
- **Birgitte (forælder, on a phone-sized window)**: ugeplan, reporting fravær, the inbox.

Compare against the same clicks with no load. A screen that takes over about half a second to fill, a drag that lags, or a spinner after saving is worth noting with the time, so it can be found in the traces.

## 3. Generate load

Install k6 once with `winget install --id GrafanaLabs.k6 -e`, then open a new terminal. Seed first, with the Aspire stack running.

```powershell
pwsh scripts/loadtest.ps1 -Scenario morning                          # Storskolen, realistic morning peak, 10 min
pwsh scripts/loadtest.ps1 -Scenario morning -Intensity 5             # every person five times as busy
pwsh scripts/loadtest.ps1 -Scenario morning -School hyldebakkeskolen -Duration 5m
```

**`morning`** ([loadtest/morning.js](../../../loadtest/morning.js)) is scenario 1 of the task. It ramps up over 2 minutes and then holds for `-Duration`:

- Every staff login opens Min oversigt, their schedule, vikartimer and inbox, every 1–3 minutes.
- 30% of the parents open the ugeplan, the class schedule, their inbox and fravær every 2–5 minutes, and 5% of the time they report fravær.
- Up to 3 admins watch the dashboard, vikardækning, today's fravær and leave requests every 20–60 seconds.

`-Intensity` divides every think time. 1 is the realistic peak. To find the point where it starts to slow (the knee), step through 1, 2, 5, 10 and 20, and note the requests per second at the last run that still passes.

Each run gets a test id (`morning-storskolen-20261219-0815`). The script opens k6's live dashboard at http://127.0.0.1:5665 and saves an HTML report to `loadtest/results/<test id>.html`. When `loadtest/.env` exists, it also sends the metrics to Grafana (section 5). k6 exits non-zero when a threshold fails.

Not written yet (task 80 Phase 2): schema building, the ferieindmelding evening, a message to all parents, and the soak test. Each one is a new `loadtest/<scenario>.js` built on [loadtest/lib.js](../../../loadtest/lib.js), and is added to `-Scenario`'s `ValidateSet`.

## 4. What to measure, and what's good or bad

The thresholds are hard limits from the task 80 decisions.

**Client side (k6, and Grafana's load-test dashboard)**

| Metric | Good | Look closer | Fails |
|---|---|---|---|
| p95 reads (`http_req_duration{kind:read}`) | under 150 ms | 150–300 ms | over 300 ms |
| p95 writes (`kind:write`; fravær now, schema edits later) | under 150 ms | 150–500 ms | over 500 ms |
| Failed requests (`http_req_failed`) | 0 | — | 0.1% or more |
| 5xx responses (`server_errors`) | 0 | — | any |
| Login p95 (Keycloak token) | under 300 ms | 300 ms–1 s | over 1 s |
| Requests per second as `-Intensity` rises | rises in step | rises more slowly | flat while VUs rise, which means saturated |

A p95 per endpoint that climbs while the number of users stays flat points to the bottleneck. A rising median for every endpoint at once means a shared resource is running out: CPU, the connection pool or the thread pool. One slow endpoint usually means a slow query.

**Server side (Aspire dashboard → `api`)**

| Where | Metric | Bad sign |
|---|---|---|
| Metrics | `http.server.request.duration` per `http.route` | Same as k6 minus network. If k6 is much slower, the client machine is the limit. |
| Metrics | `http.server.active_requests` | Keeps climbing: requests are queueing. |
| Metrics | `dotnet.thread_pool.queue.length` | Above 0 for a sustained time means thread starvation (sync-over-async, blocking I/O). |
| Metrics | `dotnet.process.cpu.time` (as a rate), `dotnet.process.memory.working_set`, `dotnet.gc.last_collection.heap.size` | CPU pinned near cores × 100%. Heap that only grows in a long run means a leak. |
| Metrics | `microsoft.entityframeworkcore.queries` against requests | Queries per request well above ~10 for a list screen means N+1. |
| Traces | the slowest request of an endpoint | Many `Npgsql` spans means N+1. One long span means a missing index or too much data. Copy the SQL and run `EXPLAIN ANALYZE` in pgAdmin. |
| Structured logs | level Error | Every 5xx has an exception here. |

**Containers**: `docker stats` shows CPU and memory for `postgres-*` and `keycloak`. Postgres near 100% CPU means slow queries. Keycloak busy during the ramp is expected, because every VU logs in then.

Machine speed matters little for query counts and N+1 problems. Absolute capacity ("how many schools per VPS") is Phase 3, run on prod images capped to the VPS size.

## 5. Charts in Grafana

The dashboard is **Skoleoverblikket – Load test** (uid `skoleoverblikket-loadtest`), generated by [build_dashboards.py](../../../infrastructure/grafana/build_dashboards.py) like the other dashboards. It has a verdict row (p95 reads and writes, failed requests, 5xx, peak users, requests per second), the same metrics over time, and an endpoint table sorted by p95. Pick the run with the **Test id** variable and set the time range around it. The script prints a link.

One-time setup:

1. Grafana Cloud portal → the stack → Prometheus → *Send metrics*. Copy the remote-write URL and the instance ID. Then go to Access Policies, create a token with only the `metrics:write` scope, and copy the token.
2. Copy `loadtest/.env.example` to `loadtest/.env` (gitignored) and fill in the three values. Never commit it.
3. Push the dashboard with the [grafana skill](../grafana/SKILL.md): `update_dashboard` with `infrastructure/grafana/dashboards/loadtest.json`, folder `skoleoverblikket`, overwrite.

The k6 metrics carry only `testid`, `name`, `kind`, `scenario`, `status` and `method`, never `job="Skoleoverblikket.Api"`, so prod dashboards and alerts never see them. Durations are sent as native histograms (`k6_http_req_duration_seconds`). If a panel is empty after a run, check that series in Explore first.

To keep a run's charts, use *Share → Snapshot* on the dashboard with the run's time range. Metrics in Grafana Cloud expire after the retention period. To compare runs before and after a fix, open two tabs with different test ids. Write the numbers per scenario in `docs/PERFORMANCE.md` (Phase 4): the test id, intensity, p95 reads and writes, failed requests, and the knee.

Without Grafana, the k6 live dashboard and the HTML report in `loadtest/results/` show the same client-side charts for a single run.

## Never

- Never point anything here at production. The seed tool refuses unless the database, Keycloak, storage and SMTP are all local. The k6 scripts default to localhost: never set `API_URL` or `KEYCLOAK_URL` to a prod host.
- Never commit `loadtest/.logins/`, `loadtest/.env` or `loadtest/results/`.
- Never add the seed password or load-test logins to the Keycloak realm file.
