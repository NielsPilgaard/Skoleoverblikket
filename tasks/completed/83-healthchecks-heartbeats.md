---
title: 'Backup heartbeats on Healthchecks.io'
purpose: 'Give the backup agent its four heartbeats on a service whose plan allows them, set up by a script.'
description: >-
  Our elmah.io plan allows one heartbeat, and the backup agent needs four (WAL,
  backup, drill, verify). Move them to Healthchecks.io through the agent's
  existing Ping provider: a script creates the four checks through its API and
  writes the ping URLs into backup.env. No agent code changes. elmah.io stays
  for errors and deployments.
status: 'Done'
---

# Backup heartbeats on Healthchecks.io

## TL;DR

**Done 2026-12-08, by hand instead of the script.** Niels created the four checks on Healthchecks.io and put their ping URLs into `backup.env` with `Heartbeats_Provider=Ping` and `Heartbeats_Ping_FailSuffix=/fail`. The script below was never written; write it only if the checks must be recreated often. A test failure ping reached Niels by email. Docs now name Healthchecks.io (DEPLOYMENT.md, manual-steps.md, task 54).

- The backup agent sends four heartbeats ([DEPLOYMENT.md](../../docs/DEPLOYMENT.md#self-hosted-postgres-and-the-backup-agent)): WAL with the agent's overall health every 5 minutes, backup daily, drill and verify weekly. Our elmah.io plan allows one.
- The agent already supports `Heartbeats_Provider=Ping`: a GET to a URL is a heartbeat, the URL plus `/fail` a failure. That is Healthchecks.io's format, so no agent code changes.
- New `scripts/healthchecks-heartbeats.ps1`, a dry run unless `-Apply`: creates the four checks through the Healthchecks.io API (idempotent by name), connects them to the project's alert channels, and writes `Heartbeats_Provider=Ping` and the four ping URLs into `~/.skoleoverblikket/prod/backup.env`, next to the bucket keys from [ovh-backup-buckets.ps1](../../scripts/ovh-backup-buckets.ps1).
- Size S. Owner: Niels + agent (Niels makes the account and the API key). Not urgent: no customers yet. It blocks [54](../54-move-vps.md)'s `prepare`, which won't deploy without the heartbeat settings.

## Why Healthchecks.io

- The free plan has 20 checks, so it costs nothing.
- It's an EU company (Latvia). Check its data location before signing up: EU vendors first, data in the EU.
- Its API creates checks with `unique: ["name"]`, so a script can run again without making duplicates.
- Rejected: a higher elmah.io plan (costs money for four pings), and folding all four into the single WAL heartbeat (needs agent code, and one alert can't say what broke).

## Plan

1. Niels: create a Healthchecks.io account and project, add an email integration, and create a project API key (read-write).
2. Script, with the key in `$env:HEALTHCHECKS_API_KEY`:
   - `POST https://healthchecks.io/api/v3/checks/` per check with `name`, `timeout`, `grace`, `unique: ["name"]` and `channels: "*"`. Check the field names and units against the current API docs before writing it.
   - Timeouts and grace periods from the agent's schedule. Today: WAL 30 minutes, backup 1 day, drill and verify 7 days. Read the real schedule from [AgentOptions.cs](../../infrastructure/backup-agent/AgentOptions.cs) instead of copying these numbers.
   - Write `Heartbeats_Provider=Ping`, `Heartbeats_Wal`, `Heartbeats_Backup`, `Heartbeats_Drill` and `Heartbeats_Verify` (the ping URLs) into `backup.env`, keeping its other lines. Never print the ping URLs: anyone with one can mark a check healthy.
   - Then send one `/fail` and one success ping to the WAL check and confirm through the API that it went down and up. The email is the proof that alerts arrive.
3. Docs: replace the elmah.io heartbeat step in [manual-steps.md](../../infrastructure/vps/manual-steps.md) (Before 4) and task 54 step 2 with the script. In DEPLOYMENT.md, name Healthchecks.io as the provider we use.

## Done when

- The four checks exist, `backup.env` has their ping URLs, and a second run changes nothing.
- A test failure on the WAL check reached Niels by email.
- After the 54 cutover, all four checks are green within a week (the drill and verify run weekly).
