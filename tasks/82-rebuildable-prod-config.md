---
title: 'Prod Keycloak and the smoke school as config, not hand-made state'
purpose: 'Make a production server rebuildable from scratch: Keycloak settings, logins and the smoke school come from scripts, not from clicks nobody wrote down.'
description: >-
  A fresh prod Keycloak database imports only the stripped realm file, so SMTP,
  the admin client secret and every login must be recreated by hand, and the
  Smoketest Friskole is hand-made data. Extend sync-keycloak-auth.ps1 to also
  set SMTP and the admin client secret, add a script that creates the
  superadmin and smoke logins, and seed the smoke school through the public API.
  Idempotent, secrets from the password manager, proven on the local fake prod.
status: 'Built, waiting for the prod run'
---

# Prod Keycloak and the smoke school as config, not hand-made state

## TL;DR

- Today a new prod server (or a restore without the Keycloak database) starts with a realm that has dev SMTP settings, a newly generated admin client secret that doesn't match Dokploy, no superadmin and no smoke login. The smoke school would have to be clicked together again before the CD smoke test passes.
- Three idempotent pieces, each run from a developer's PC through the SSH tunnel, each a dry run unless `-Apply`:
  1. [sync-keycloak-auth.ps1](../scripts/sync-keycloak-auth.ps1) also brings **SMTP** and the **`skoleoverblikket-admin` client secret** in line.
  2. A logins step creates the **superadmin** (two-factor required on first login) and the **smoke admin**, with passwords from the password manager.
  3. A seed step creates **Smoketest Friskole** through the public API: school, free access, klasser, one schema with lektioner. Enough for [smoke.spec.ts](../web/tests/smoke/smoke.spec.ts).
- Done when an empty Keycloak and app database on the local fake prod ([prod-db.ps1](../scripts/prod-db.ps1) `local-up`) reach a passing smoke test with only these scripts, and a second run changes nothing.
- Size M. Owner: Niels + agent (Niels holds the secrets and runs it against prod). After [54](completed/54-move-vps.md).

## Built (2026-12-16, branch `feat/82-rebuildable-prod-config`)

- [sync-keycloak-auth.ps1](../scripts/sync-keycloak-auth.ps1) now also checks SMTP (`$env:Smtp_Username`, `$env:Smtp_Password`, Scaleway TEM host and port as in `appsettings.json`, from address from the realm file), the `skoleoverblikket-admin` secret (`$env:Keycloak_AdminClientSecret`), and with `-Superadmin <email>` that login. Each is skipped, not failed, when its input is missing, so the old way of running it still works.
- [seed-smoke-school.ps1](../scripts/seed-smoke-school.ps1) creates Smoketest Friskole through the public API. With `-Superadmin` it also gives free access.
- The local fake prod now serves the site on `http://localhost:18081` (with its Keycloak redirect) and has a stand-in files bucket, so the smoke spec and the seed run against it.
- Proven on a fresh `prod-db.ps1 local-up`: sync and seed with `-Apply`, the smoke spec passes, a second run of both is all `ok`. Free access was checked with a superadmin who finished first login (new password, authenticator app) in the browser.
- Order documented in [DEPLOYMENT.md](../docs/DEPLOYMENT.md#a-new-server-or-an-empty-keycloak-database); [manual-steps.md](../infrastructure/vps/manual-steps.md) points there.

Choices made while building:

- **The smoke admin comes from signup, not from the logins step.** A Keycloak user alone can't log in to the app: it needs `tenant_id` and a staff row, which signup creates together with the school and its standard fag. So the logins step only handles the superadmin.
- **Free access, not a Stripe test subscription** (the open question's leaning). Without `-Superadmin` the seed skips it and warns that the smoke test fails when the 30-day trial ends.
- **The master realm admin stays by hand** (the other leaning): the scripts log in with it.
- **The superadmin gets `UPDATE_PASSWORD` and `CONFIGURE_TOTP`** with a temporary password the script asks for. So the seed's free-access step works only after that person has logged in once in the browser.
- **SMTP password**: Keycloak never returns it, so the script writes it only when another SMTP field differs, no password is set, or `-ResetSmtpPassword` is passed.
- **Logins step lives in sync-keycloak-auth.ps1**, not its own script: it reuses the tunnel and master-admin login.
- If the app database came back without Keycloak's, the seed stops instead of signing up a second school with the same name (detected only with `-Superadmin`).

Review fixes (2026-12-17, PR 210), not yet re-run on the local fake prod: the seed grants free access by the smoke login's `tenant_id` instead of by name (which also works before the school has a subscription row), finishes lektioner a partial run left out, and stops with a pointer to DEPLOYMENT.md on a login without a school. DEPLOYMENT.md runs `bootstrap-admin` with Keycloak stopped and covers rebinding a recreated smoke login. Logout returns to the current origin, so the local site on 18081 works.

Second review round: `sync-keycloak-auth.ps1 -Superadmin` refuses to promote an existing login without the role (signup lets anyone create one with the operator's email) and exits 1. The seed starts the subscription right after signup, so the backoffice lookup sees the school, and places lektioner on the skema's own time slots. DEPLOYMENT.md: a SQL check for a smoke school without a subscription, a first name for a hand-made smoke login, waiting out a running signup before deleting an orphan, and starting Keycloak again after an interrupted `bootstrap-admin`.

Left (Niels): a fresh `local-up` with both scripts again (the fixes above), then run both scripts once against prod, dry run first, and check the output is all `ok` after `-Apply`. Today's prod SMTP from address or credentials may differ from what the script wants; the dry run shows which.

## Why

- [53](53-restore-drill.md)'s full-rebuild drill and a future [bigger VPS](completed/54-move-vps.md#later-bigger-vps) both need this. A restore that brings back the databases is fine; a rebuild without the Keycloak database is not.
- There are no real schools yet, so the cost of getting this wrong is low now and high later.
- [sync-keycloak-auth.ps1](../scripts/sync-keycloak-auth.ps1) already does this for login flows and policies, and says that SMTP, clients and users are left alone. This task closes that gap instead of adding a second mechanism.

## What stays as it is

- **Nothing is seeded in Production by the API** (AGENTS.md, Security). The seed step is an outside client of the public API, like [seed-data.ps1](../scripts/seed-data.ps1), so the rule holds.
- **The realm file stays dev-only.** The Keycloak image keeps stripping users and secrets. Prod values never enter the repo.
- Users and data that real schools create are out of scope: they come back from backups ([RESTORE.md](../docs/RESTORE.md)), not from scripts.

## Plan

### 1. Keycloak realm settings (extend sync-keycloak-auth.ps1)

- **SMTP**: host, port, from address, display name, STARTTLS, username and password, from parameters or environment variables (Scaleway TEM, the same credentials as the API's `Smtp__*`). Compare with the live realm, fix what differs, never print the password.
- **Admin client secret**: set `skoleoverblikket-admin`'s secret to the value Dokploy gives the API (`Keycloak_AdminClientSecret`), so the two can't drift after a fresh import. Report "differs" without printing either value.
- Same output as today: `ok` / `would change` / `changed`, and a second run is all `ok`.

### 2. Logins

- **Superadmin**: created if missing, with the superadmin role, `CONFIGURE_TOTP` as a required action and a temporary password, so the first login sets the second factor ([64](64-account-self-service-mfa.md)).
- **Smoke admin**: created if missing, password from `SMOKE_PASSWORD` (the GitHub secret's value), email verified, no required actions, so the CD smoke test can log in.
- Existing users are left alone except for the role checks. The script never resets a password of a user that exists.
- Open: a new step in sync-keycloak-auth.ps1 or its own script. Decide by size when building it.

### 3. Smoketest Friskole

- Through the public API as the superadmin (or the smoke admin once it exists): create the school if no school with that name exists, give it free access ([SuperAdminFreeAccessController.cs](../api/Skoleoverblikket.Api/Controllers/SuperAdminFreeAccessController.cs)) so no Stripe subscription is needed, link the smoke admin as admin, then a few klasser, rooms and lærere and one schema with lektioner.
- Idempotent by name: a second run finds the school and skips what exists.
- Fake data only ([44](completed/44-auto-rollback.md) D3). It may show in the backoffice and get the welcome email.

### 4. Prove it on the local fake prod

- `prod-db.ps1 local-up` gives prod's compose with an empty Keycloak database. Run steps 1–3 against it, then the smoke spec against `http://localhost:18080`. Run all three again: everything `ok`.
- Document the order in [DEPLOYMENT.md](../docs/DEPLOYMENT.md) next to the sync-keycloak-auth.ps1 section, and add "run the bootstrap" to the new-server list in [manual-steps.md](../infrastructure/vps/manual-steps.md).

## Open questions

- **Free access vs. a Stripe test subscription** for the smoke school. Leaning free access: the smoke test checks the app, not billing.
- **Master realm admin**: also scripted, or stays the one thing created by hand on first boot (it's what the scripts log in with)? Leaning by hand.

## Testing

No tUnit or Playwright tests beyond the existing smoke spec: these are ops scripts ([TESTING.md](../docs/TESTING.md)). The local fake prod run in step 4 is the proof.

## Done when

- From an empty Keycloak and app database on the local fake prod, the three steps make the smoke spec pass, and a second run changes nothing.
- They have been run once against prod with `-Apply` and report everything `ok`.
- DEPLOYMENT.md and manual-steps.md point to them.
