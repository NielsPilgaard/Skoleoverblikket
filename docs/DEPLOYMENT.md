---
title: 'Deployment'
description: >-
  Every secret and environment variable the API needs to start in production,
  which have hardcoded defaults that need overriding, and how to generate
  required secrets.
status: 'Living'
purpose: Checklist for standing up or reconfiguring a production deployment.
---

# Production deployment — environment variables

This document lists every secret and environment variable that must be set before the API can run in production. The API reads configuration via ASP.NET Core's standard provider chain: `appsettings.json` → `appsettings.Production.json` → **environment variables** (highest priority). Use environment variables for all secrets; never commit secret values to source control.

ASP.NET Core maps environment variables to the config key hierarchy using `__` (double underscore) as the section separator. Examples below use that convention.

---

## Required — API will not start without these

| Environment variable                   | Config key                            | Description                                                                                                                |
| -------------------------------------- | ------------------------------------- | -------------------------------------------------------------------------------------------------------------------------- |
| `ConnectionStrings__skoleoverblikket-db` | `ConnectionStrings:skoleoverblikket-db` | PostgreSQL connection string. Example: `Host=db;Database=skoleoverblikket;Username=app;Password=…`                              |
| `Keycloak__AdminClientId`              | `Keycloak:AdminClientId`              | Client ID of the Keycloak service-account used for admin API calls (e.g. `skoleoverblikket-admin`).                             |
| `Keycloak__AdminClientSecret`          | `Keycloak:AdminClientSecret`          | Secret for the admin Keycloak client. Generate in the Keycloak console → Clients → Credentials.                            |
| `ObjectStorage__AccessKey`             | `ObjectStorage:AccessKey`             | OVHCloud Object Storage access key (S3-compatible).                                                                        |
| `ObjectStorage__SecretKey`             | `ObjectStorage:SecretKey`             | OVHCloud Object Storage secret key.                                                                                        |
| `ObjectStorage__PresignedUploadSigningKey` | `ObjectStorage:PresignedUploadSigningKey` | Random secret used to HMAC-sign upload confirm tokens. **Minimum 32 characters.** Generate with: `openssl rand -base64 32` |
| `Stripe__SecretKey`                    | `Stripe:SecretKey`                    | Stripe live secret key (`sk_live_…`).                                                                                      |
| `Stripe__WebhookSecret`                | `Stripe:WebhookSecret`                | Stripe webhook signing secret (`whsec_…`). Set after creating the webhook endpoint in the Stripe dashboard. The endpoint must send every event listed in [STRIPE_LOCAL.md](STRIPE_LOCAL.md#webhook-events-the-app-handles). |

---

## Required — hardcoded defaults in appsettings.json that must be overridden in production

These have non-empty values in `appsettings.json` that are correct for production _unless_ your deployment differs.

| Environment variable               | Default value                                    | When to override                                                   |
| ---------------------------------- | ------------------------------------------------ | ------------------------------------------------------------------ |
| `Keycloak__Authority`              | `https://auth.skoleoverblikket.dk/realms/Skoleoverblikket` | Only if you use a different Keycloak hostname.                     |
| `ObjectStorage__ServiceUrl`        | `https://s3.rbx.io.cloud.ovh.net/`               | Only if you switch S3 regions or providers.                        |
| `ObjectStorage__DefaultBucketName` | `skoleoverblikket`                                    | Only if you use a different bucket name.                           |
| `ObjectStorage__PublicEndpoint`    | `https://s3.rbx.io.cloud.ovh.net`                | Only if the public download base URL differs from the service URL. |
| `Smtp__Host`                       | `smtp.tem.scaleway.com`                          | Only if you switch transactional email providers.                  |
| `Smtp__MaxRecipientsPerMessage`    | `10`                                             | When Scaleway Support raises the recipients-per-email quota. Bcc batches use one less (To takes a slot). |

---

## Optional

| Environment variable        | Default                     | Description                                                                                 |
| --------------------------- | --------------------------- | ------------------------------------------------------------------------------------------- |
| `App__BaseUrl`              | `https://app.skoleoverblikket.dk` | The app. Absolute URLs in emails, Stripe return URLs and the storage CORS origin.          |
| `Keycloak__MetadataAddress` | _(empty — auto-discovered)_ | Override only if your Keycloak OIDC discovery endpoint is at a non-standard path.           |
| `ElmahIo__ApiKey`           | _(empty — disabled)_        | elmah.io API key. Error logging to elmah.io activates only when both this and `ElmahIo__LogId` are set. In `docker-compose.prod.yml`, set the host-side variable `ElmahIo_ApiKey` (single underscore) — Compose maps it to the container config key `ElmahIo__ApiKey`. |
| `ElmahIo__LogId`            | _(empty — disabled)_        | elmah.io log ID (GUID). Only errors (uncaught request exceptions and `LogLevel.Error`+) are sent. In `docker-compose.prod.yml`, set the host-side variable `ElmahIo_LogId` (single underscore) — Compose maps it to the container config key `ElmahIo__LogId`. |
| `BackupStatus__AccessKey`   | _(empty — card says "ikke sat op")_ | Key for the backup agent's ops bucket, used by the backoffice backup card. Must only be able to **read** `skoleoverblikket-ops`, never write or delete. In `docker-compose.prod.yml`: `BackupStatus_AccessKey`. |
| `BackupStatus__SecretKey`   | _(empty)_                   | Secret for the key above. In `docker-compose.prod.yml`: `BackupStatus_SecretKey`. `BackupStatus__ServiceUrl` comes from `OpsBucket_ServiceUrl` (OVH RBX when unset), and `BackupStatus__BucketName` defaults to `skoleoverblikket-ops`. |
| `Llm__ApiKey` | _(empty — AI features hidden)_ | Scaleway IAM secret key with access to Generative APIs only. Turns on skemaimport and ugeplan suggestions. In `docker-compose.prod.yml`: `Llm_ApiKey`. |
| `Llm__PaidMonthlyBudgetEur`, `Llm__FreeMonthlyBudgetEur` | `10`, `3` | What one school's AI calls may cost per calendar month (UTC), with a paid subscription and without (trial or free access). There is no limit across schools. Usage is in the `LlmUsages` table. See [PRICING.md](PRICING.md#ai-use). |
| `Llm__Model`, `Llm__Models__<Feature>` | `deepseek-v4.1-flash-1017` | Default model, and an override per feature: `Llm__Models__SchemaImport`, `Llm__Models__WeekPlanSuggestion` (ugeplan suggestions, picked by the task 66 eval). |
| `Llm__Prices__<model>__InputPerM`, `__OutputPerM` | In `appsettings.json` | EUR per million tokens, from [Scaleway's price list](https://www.scaleway.com/en/pricing/model-as-a-service/). The API won't start if a model in use lacks either price, because the budgets couldn't be enforced. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | _(empty — disabled)_      | Grafana Cloud OTLP gateway URL. Logs, metrics and traces are exported only when set. Dashboards and alert rules: [infrastructure/grafana/](../infrastructure/grafana/README.md). |
| `OTEL_EXPORTER_OTLP_HEADERS`  | _(empty)_                 | `Authorization=Basic <base64 instanceId:token>` for the Grafana Cloud OTLP gateway.         |

---

## Dokploy variables for the app stack

What Dokploy's Environment tab sets for `docker-compose.prod.yml`. Compose maps each one to the container setting in the second column (single `_` on the host, `__` in the container). The optional ones above (`ElmahIo_*`, `BackupStatus_*`, `Llm_ApiKey`, `OTEL_*`) work the same way. Compose doesn't pass on the other `Llm__*` settings, so they can't be changed in Dokploy: change the AI budgets, models and prices in `appsettings.json` and deploy.

| Variable (Dokploy env) | Container setting | Description |
| --- | --- | --- |
| `DATABASE_URL` | API `ConnectionStrings__skoleoverblikket-db`, and the `migrate` service | App database connection string (Npgsql: `Host=...;Port=...;Username=...;Password=...;Database=...`). The `migrate` service applies `migration_script.sql` with it before the API starts on every deploy, so the user needs DDL rights. No value may contain `;` or be quoted: `migrate` stops with an error on a quoted value. |
| `Keycloak_WebClientId` | API `Keycloak__WebClientId` | Public client of the web app, `skoleoverblikket-web`. |
| `Keycloak_AdminClientId`, `Keycloak_AdminClientSecret` | API `Keycloak__AdminClientId`, `__AdminClientSecret` | Service-account client for the Keycloak admin API, `skoleoverblikket-admin`. Rotate the secret in Keycloak → Clients → Credentials. |
| `ObjectStorage_ServiceUrl`, `ObjectStorage_PublicEndpoint`, `ObjectStorage_DefaultBucketName` | API `ObjectStorage__*` | File storage endpoint and bucket. Compose passes these as set, so set them in Dokploy even though `appsettings.json` has the same values. |
| `ObjectStorage_AccessKey`, `ObjectStorage_SecretKey` | API `ObjectStorage__AccessKey`, `__SecretKey` | Key for the files bucket. |
| `ObjectStorage_PresignedUploadSigningKey` | API `ObjectStorage__PresignedUploadSigningKey` | HMAC key for upload confirm tokens, at least 32 characters. See [Generating secrets](#generating-secrets). |
| `Smtp_Username`, `Smtp_Password` | API `Smtp__Username`, `__Password` | Scaleway TEM SMTP credentials. |
| `Stripe_SecretKey`, `Stripe_WebhookSecret` | API `Stripe__SecretKey`, `__WebhookSecret` | Stripe live secret key and webhook signing secret. |
| `Stripe_BasePriceIdMonthly`, `Stripe_BasePriceIdYearly` | API `Stripe__BasePriceId*` | Price IDs of the base plan ([PRICING.md](PRICING.md)). |
| `Stripe_ModulePriceIds_ParentModule_Monthly`, `_Yearly`, `Stripe_ModulePriceIds_BoardModule_Monthly`, `_Yearly` | API `Stripe__ModulePriceIds__<Module>__<Interval>` | Price IDs of the paid modules. |
| `KEYCLOAK_DB_URL` | Keycloak `KC_DB_URL` | JDBC URL of Keycloak's database, e.g. `jdbc:postgresql://<host>:5432/keycloak`. |
| `KEYCLOAK_DB_USERNAME`, `KEYCLOAK_DB_PASSWORD` | Keycloak `KC_DB_USERNAME`, `KC_DB_PASSWORD` | Keycloak's database login. |
| `API_IMAGE`, `WEB_IMAGE`, `KEYCLOAK_IMAGE` | image | Optional, default `ghcr.io/nielspilgaard/skoleoverblikket-<name>:latest`. `deploy.mjs` sets all three to the release tag on every deploy. |

There is no Keycloak admin password variable: prod has no bootstrap admin (see below).

### Keycloak admin console

The master realm (`/realms/master`, `/admin/master`) answers 403 on `auth.skoleoverblikket.dk`. The admin REST API (`/admin/realms/*`) stays public, because the API calls it with the `skoleoverblikket-admin` service account, whose token comes from the app realm. Keycloak listens on the VPS's `127.0.0.1:8180`, and `KC_HOSTNAME_ADMIN` points the console there:

```bash
ssh -N -o ExitOnForwardFailure=yes -L 8180:127.0.0.1:8180 ubuntu@<vps>
# then open http://localhost:8180/admin/master/console/
```

Stop a local Keycloak first (Aspire's also uses 8180). Without `ExitOnForwardFailure`, ssh only warns that the port is taken, and the console you log in to is your local one.

Master realm admins are personal users with OTP required, never a shared `admin`. Locked out (no admin left, or lost OTP): create a temporary admin with `bootstrap-admin`, log in through the tunnel, fix your user, then delete the temporary one. Keycloak requires every node to be stopped while `bootstrap-admin` runs, so it runs in a throwaway container with the same database settings, and logins are down for that minute:

```bash
KC=$(docker ps -qf label=com.docker.compose.service=keycloak)
IMAGE=$(docker inspect --format '{{.Config.Image}}' $KC)
docker stop $KC
docker run --rm -it --network dokploy-network \
  --env-file <(docker inspect --format '{{range .Config.Env}}{{println .}}{{end}}' $KC | grep '^KC_DB') \
  $IMAGE bootstrap-admin user
docker start $KC
```

Wait for it to report healthy (`docker ps`) before you log in. If the steps stop after `docker stop`, Keycloak stays stopped (its restart policy doesn't undo a stop) and running them again finds no container. Start it first: `docker start $(docker ps -aqf label=com.docker.compose.service=keycloak -f status=exited)`.

---

## Keycloak realm changes

Keycloak imports `infrastructure/keycloak/realms/Skoleoverblikket-realm.json` only when the realm doesn't exist yet. A change to realm settings in that file reaches a fresh database, not production.

Login settings (password, OTP and WebAuthn policy, required actions, event listeners, our own authentication flows and their bindings) are synced by a script. So are SMTP and the `skoleoverblikket-admin` client secret when their variables are set, and with `-Superadmin` your superadmin login. Given the VPS, it opens the tunnel above for the run and closes it after. It only lists the differences until you add `-Apply`:

```bash
pwsh scripts/sync-keycloak-auth.ps1 ubuntu@<vps> -AdminUser <your master admin>
pwsh scripts/sync-keycloak-auth.ps1 ubuntu@<vps> -AdminUser <your master admin> -Apply
```

### A new server or an empty Keycloak database

A restore that brings back the Keycloak database needs none of this. Without it, Keycloak imports the realm from its image: dev SMTP (Mailpit), a new random admin client secret that doesn't match Dokploy, so signup and invitations fail with 502, and no logins. Then, in this order:

1. Your master realm admin, by hand: `bootstrap-admin` with Keycloak stopped ([above](#keycloak-admin-console)), start Keycloak again, log in through the tunnel, create your personal admin with OTP, delete the temporary one.
2. Realm settings and your superadmin. Copy the values from Dokploy's environment and the password manager without typing them into the command line:

   ```powershell
   $env:Smtp_Username = Read-Host
   $env:Smtp_Password = Read-Host -MaskInput
   $env:Keycloak_AdminClientSecret = Read-Host -MaskInput
   pwsh scripts/sync-keycloak-auth.ps1 debian@<vps> -AdminUser <your master admin> -Superadmin <your email>
   pwsh scripts/sync-keycloak-auth.ps1 debian@<vps> -AdminUser <your master admin> -Superadmin <your email> -Apply
   ```

   A new superadmin gets a temporary password the script asks for, and sets a new password and an authenticator app on first login. Log in once at app.skoleoverblikket.dk before step 3. The script never changes an existing user's password, and refuses to give the role to a login that exists without it: anyone can sign up a school with your email first. If that login is yours, add the role in the admin console; if not, delete it and run again. After rotating the SMTP password, add `-ResetSmtpPassword`: Keycloak doesn't show the stored one, so the script can't tell it changed.
3. The smoke school, through the public API, with the GitHub `production` secrets' values:

   ```powershell
   $env:SMOKE_USER = Read-Host
   $env:SMOKE_PASSWORD = Read-Host -MaskInput
   pwsh scripts/seed-smoke-school.ps1 -Superadmin <your email>
   pwsh scripts/seed-smoke-school.ps1 -Superadmin <your email> -Apply
   ```

   It signs up "Smoketest Friskole" with the smoke login, gives free access to the school that login belongs to, and adds two lokaler, two lærere without email, two klasser and one schema with lektioner.

Both scripts can run again at any time: a second run reports everything as `ok`. Rehearse on the local fake prod ([`prod-db.ps1 local-up`](#moving-prod-onto-it-scriptsprod-dbps1)): Keycloak on `http://localhost:18180` with master admin `admin` (`PRODTEST_KC_ADMIN_PASSWORD` in the env file it writes), the site on `http://localhost:18081`, and `Keycloak_AdminClientSecret` = `prodtest`.

#### Running SQL on production

Pipe the SQL into the second command. The first finds the container's name. Both work in Bash and PowerShell 7:

```bash
ssh <vps> 'docker ps --format {{.Names}}={{.Image}} | grep skoleoverblikket-postgres'
ssh <vps> 'docker exec -i <postgres container> sh -c "PGPASSWORD=\$POSTGRES_PASSWORD psql -X -v ON_ERROR_STOP=1 -U postgres -d skoleoverblikket"'
```

Postgres asks for a password on the socket too, so the command uses the container's own `POSTGRES_PASSWORD`, which is never printed. If that fails, the superuser password was changed after the first start: use the current one from the password manager. The login is a superuser, so run a `SELECT` before any `UPDATE` or `DELETE`.

#### The smoke school exists but its login doesn't

The app database came back, Keycloak's didn't. The seed stops rather than sign up a second school by that name, but it finds the school through the backoffice, which lists only schools with a subscription. The seed starts one right after signup; a run stopped in between leaves a school it can't see. So before `-Apply`, check Postgres too:

```sql
SELECT "Id" FROM "Schools" WHERE "Name" = 'Smoketest Friskole';
```

If that returns a row, recover it as below instead of running the seed. A login recreated by hand with the same email and password doesn't help on its own: it gets a new Keycloak id, and the app matches both `tenant_id` and that id against the school's staff row. Either:

- **Start over**: in the backoffice, remove the school's free access, then delete the school (deletion refuses while free access is active), then run the seed. Only for a school the backoffice lists: one the SQL check found without a subscription isn't there, so keep it.
- **Keep the school**: in the admin console's Skoleoverblikket realm, create the user with the smoke email, a first name (the realm requires one), password (not temporary), email verified, and attribute `tenant_id` = the school's id. Then point the staff row at the new user's id (the `ID` on its page), and run the seed:

  ```sql
  UPDATE "Staff" SET "KeycloakSubject" = '<new user id>'
  WHERE "TenantId" = '<school id>' AND "Email" = '<SMOKE_USER>' AND "IsAdmin";
  ```

  It must report `UPDATE 1`.

#### A smoke login without a school

Signup creates the Keycloak login before it saves the school, and deletes the login if the save fails. If that cleanup fails too, Keycloak accepts the smoke login but the app has no school for it, and the seed stops with "the app gives it no school". Another run doesn't fix it. Check the login is orphaned before deleting it, and only once the seed run that signed up has finished or been stopped and a few minutes have passed: until then the signup request may still save the school. Then, with the `tenant_id` the seed printed and the user's ID from the admin console, both must return no rows:

```sql
SELECT "Id", "Name" FROM "Schools" WHERE "Id" = '<tenant_id>';
SELECT "TenantId" FROM "Staff" WHERE "KeycloakSubject" = '<user id>';
```

Then delete the user in the admin console and run the seed again. If either returns a row, the login isn't orphaned: don't delete it.

Anything else, apply by hand on the server, with the `admin` user (`KEYCLOAK_ADMIN_PASSWORD`). `kcadm.sh` asks for the password:

```bash
docker exec -it <keycloak container> /opt/keycloak/bin/kcadm.sh config credentials --server http://localhost:8080 --realm master --user admin
```

Login and admin events, kept 90 days (added with the security hardening in PR 65):

```bash
docker exec -it <keycloak container> /opt/keycloak/bin/kcadm.sh update events/config -r Skoleoverblikket -s eventsEnabled=true -s eventsExpiration=7776000 -s adminEventsEnabled=true -s adminEventsDetailsEnabled=true
```

```bash
docker exec -it <keycloak container> /opt/keycloak/bin/kcadm.sh update realms/Skoleoverblikket -s attributes.adminEventsExpiration=7776000
```

Check the result under Realm settings → Events in the admin console.

Admin API scope for the service account (Keycloak 26.8.2). Since 26.8.2 the admin REST API rejects tokens without the `kc-admin-api` scope with 401, and the upgrade adds that scope only to Keycloak's own clients. Until `skoleoverblikket-admin` has it, school signup and every invitation fail with 502. Do this right after the first deploy that runs 26.8.2, because the scope only exists once Keycloak has migrated. In the admin console: Clients → `skoleoverblikket-admin` → Client scopes → Add client scope → `kc-admin-api` → Add as Default. Or with `kcadm.sh`:

```bash
KC="docker exec -i <keycloak container> /opt/keycloak/bin/kcadm.sh"
CID=$($KC get clients -r Skoleoverblikket -q clientId=skoleoverblikket-admin --fields id --format csv --noquotes)
SID=$($KC get client-scopes -r Skoleoverblikket --fields id,name --format csv --noquotes | grep ',kc-admin-api$' | cut -d, -f1)
$KC update clients/$CID/default-client-scopes/$SID -r Skoleoverblikket
```

Check it by inviting a staff member: the invitation is sent instead of failing.

The app moved to `app.skoleoverblikket.dk`, and the static marketing site in `site/` took over `skoleoverblikket.dk` ([marketing-site-astro](adr/marketing-site-astro.md)). Roll it out in this order:

1. DNS: an `A` record for `app.skoleoverblikket.dk` pointing at the VPS. Wait until it resolves, so Traefik can get its certificate on the first request.
2. Keycloak: allow the new address on the web client, keeping the old one until the deploy is done. Logins on the new host fail with "Invalid parameter: redirect_uri" until this is done.

   ```bash
   KC="docker exec -i <keycloak container> /opt/keycloak/bin/kcadm.sh"
   CID=$($KC get clients -r Skoleoverblikket -q clientId=skoleoverblikket-web --fields id --format csv --noquotes)
   $KC update clients/$CID -r Skoleoverblikket -s 'redirectUris=["http://localhost:5173/*","https://app.skoleoverblikket.dk/*","https://skoleoverblikket.dk/*"]' -s 'webOrigins=["http://localhost:5173","https://app.skoleoverblikket.dk","https://skoleoverblikket.dk"]'
   ```

3. Merge and deploy. `deploy.mjs` sets `SITE_IMAGE`, and the CD watch checks both hosts.
4. Check that logging in on `https://app.skoleoverblikket.dk` works and that `curl -H 'Accept: text/markdown' https://skoleoverblikket.dk/om` returns Markdown. Then run the update in step 2 again without the two `https://skoleoverblikket.dk` entries.

Add a step here for each later realm change.

### Migration CLI login

The [migrate CLI](MIGRATION_HELP.md#the-migrate-cli) logs in through its own client, `skoleoverblikket-cli`, with a code approved in the browser (device grant). **Keep the client turned off between migrations.** It is public, so while it is on, anyone can start a login and try to trick an administrator into approving it, which would give them that administrator's access. The Keycloak image ships it turned off. Only approve a code your own terminal just printed.

A realm that is older than the client needs it created once. From the repo root:

```bash
jq '.clients[] | select(.clientId == "skoleoverblikket-cli") | .enabled = false' infrastructure/keycloak/realms/Skoleoverblikket-realm.json > ~/skoleoverblikket-cli.json
```

Then in the [admin console](#keycloak-admin-console), in the Skoleoverblikket realm: Clients → Import client → that file → Save. For a local Keycloak, leave out `.enabled = false`.

Turn it on before a migration and off after: Clients → `skoleoverblikket-cli` → the switch at the top right. Once it is off, no new login can start and the CLI can't renew its token. A token already handed out lasts at most 5 minutes.

---

## Self-hosted Postgres and the backup agent

From the task [54](../tasks/completed/54-move-vps.md) cutover, Postgres and the backup agent run in `docker-compose.prod.yml` behind the `selfhosted-db` profile ([postgres-backup-agent](adr/postgres-backup-agent.md)). Until then these variables are unused. Runbook: [RESTORE.md](RESTORE.md).

`docker-compose.prod.yml` is hand-written and may drift from the Aspire AppHost, which is the dev stack only. CI checks it with `docker compose config`. Its volumes are **external**, so create them once per server before the first deploy with the profile. Compose refuses to start without them, so a typo can't start an empty database:

```bash
pwsh scripts/create-prod-volumes.ps1 ubuntu@<vps>
```

### Moving prod onto it: `scripts/prod-db.ps1`

The task 54 move, scripted: `status`, `prepare`, `rehearse`, `cutover`, `rollback`, `keycloak`. Every step is a dry run until `-Apply`, checks before it changes anything, and can be run again. Without `-Prod` it runs against a throwaway fake prod in Docker on your PC (two `postgres:18` "Dokploy databases" with seeded data, and this repo's `docker-compose.prod.yml` with [scripts/prod-db/local.override.yml](../scripts/prod-db/local.override.yml)), so the whole sequence can be rehearsed first:

```bash
pwsh scripts/prod-db.ps1 local-up
pwsh scripts/prod-db.ps1 prepare -Apply
pwsh scripts/prod-db.ps1 rehearse -Apply
pwsh scripts/prod-db.ps1 cutover -Apply
pwsh scripts/prod-db.ps1 rollback -Apply
pwsh scripts/prod-db.ps1 local-down
```

With `-Prod ubuntu@<vps>` the same steps run over SSH, and Dokploy's API is reached at `DOKPLOY_URL` (the panel's HTTPS domain), or without it through a tunnel to the server's port 3000. It needs `DOKPLOY_API_KEY`, or asks for it. Generated passwords, env backups and the rollback values go to `~/.skoleoverblikket/prod`; move them into the password manager. The backup settings (buckets, keys, heartbeats) are read from `backup.env` there; `prepare` writes a template the first time.

It reads the names from `docker-compose.prod.yml` and only creates the ones that are missing, so running it twice, or on a server that already has the database, changes nothing.

| Variable (Dokploy env) | Description |
| --- | --- |
| `COMPOSE_PROFILES` | `selfhosted-db` starts `postgres` and `backup-agent`. Set before the cutover (the app keeps using the Dokploy DBs until `DATABASE_URL` and `KEYCLOAK_DB_URL` move to host `postgres`), and delete it once the profile is removed from `docker-compose.prod.yml` ([task 54 steps](../tasks/completed/54-move-vps.md#switching-to-the-backup-agent-step-by-step)). |
| (no image variables) | The Postgres and agent image tags are pinned in `docker-compose.prod.yml`, not in Dokploy, so a normal deploy never restarts the database and an upgrade is a PR. |
| `POSTGRES_PASSWORD` | Superuser password. Only used by the init script and by hand. |
| `APP_DB_PASSWORD`, `KEYCLOAK_DB_PASSWORD` | Passwords of the `skoleoverblikket` and `keycloak` roles, created on first start. `DATABASE_URL` and `KEYCLOAK_DB_PASSWORD` for Keycloak use the same values, host `postgres`. |
| (none for the data volume) | Postgres starts on `pgdata-a` or `pgdata-b`, whichever the `pg-control` volume's `active` file names. The console's Go live writes it; then Redeploy. See [RESTORE.md](RESTORE.md) §4. |
| `PG_SHARED_BUFFERS`, `PG_EFFECTIVE_CACHE_SIZE`, `POSTGRES_MEMORY` | Sized for the VPS (about 25% of Postgres' memory for shared buffers). |
| `BACKUP_AGENT_MEMORY` | Default `1g`. The drill restores to the `skoleoverblikket-drill` volume on disk, so this doesn't grow with the database. The disk needs room for one more copy of the database while a drill runs. |
| `PGBACKREST_REPO1_S3_ENDPOINT`, `PGBACKREST_REPO1_S3_REGION`, `PGBACKREST_REPO1_S3_BUCKET` | The pgBackRest repo: its own OVH bucket, not the files bucket and not the ops bucket. |
| `PGBACKREST_REPO1_S3_KEY`, `PGBACKREST_REPO1_S3_KEY_SECRET` | Read-write key for the repo bucket only. |
| `PGBACKREST_REPO1_CIPHER_PASS` | Encrypts every backup and WAL file. Keep it in the password manager: without it the backups are unreadable. Generate with `openssl rand -base64 48`. |
| `Offsite_S3Endpoint`, `Offsite_S3Region`, `Offsite_S3Bucket`, `Offsite_S3Key`, `Offsite_S3KeySecret`, `Offsite_CipherPass` | The off-site copy at Scaleway (pgBackRest repo2, and the files copy in the same bucket). Off while `Offsite_S3Bucket` is empty. Its own cipher pass, not repo1's. Not `PGBACKREST_REPO2_*`: the agent sets those for its off-site calls only. Setup: [RESTORE.md §15](RESTORE.md#15-off-site-copy-scaleway). |
| `Offsite_FilesSourceServiceUrl`, `Offsite_FilesSourceRegion`, `Offsite_FilesSourceBucket`, `Offsite_FilesSourceAccessKey`, `Offsite_FilesSourceSecretKey` | The uploaded-files bucket at OVH, with a **read-only** key, for the nightly off-site files copy. Unset: only the database goes off-site. |
| `Offsite_FilesCryptPassword`, `Offsite_FilesCryptSalt` | rclone crypt password and salt for the files copy. Generate each with `openssl rand -base64 48`; password manager and paper, or the copy is unreadable. |
| `OpsBucket_ServiceUrl`, `OpsBucket_AccessKey`, `OpsBucket_SecretKey` | The agent's **read-write** key for `skoleoverblikket-ops` (status, history, deleted-schools ledger). Give the API a separate read-only key (`BackupStatus_*` above). Lifecycle rule: delete `history/` after 400 days. |
| `Heartbeats_Wal`, `Heartbeats_Backup`, `Heartbeats_Drill`, `Heartbeats_Verify`, `Heartbeats_Offsite` | Each heartbeat's ping URL on Healthchecks.io (or the elmah.io heartbeat id with `Heartbeats_Provider=ElmahIo`). The WAL heartbeat carries the agent's overall health every 5 minutes (interval 30 min at the vendor), backup and off-site daily, drill and verify weekly. |
| `Heartbeats_Provider` | `Ping` on prod, where the four checks live on Healthchecks.io (our elmah.io plan allows one heartbeat). `ElmahIo` is the agent's default. `Ping` means any service where a request to a URL is a heartbeat and the URL plus `Heartbeats_Ping_FailSuffix` (default `/fail`) a failure, e.g. Healthchecks.io or Better Stack. |
| `Heartbeats_ElmahIo_ApiKey`, `Heartbeats_ElmahIo_LogId` | elmah.io only. A key with only *Heartbeats – Write*, not the app's logging key. |
| `Heartbeats_Ping_FailSuffix` | Appended to the ping URL to report a failure. Default `/fail`; Cronitor wants `?state=fail`. |
| `BACKUP_CONSOLE_SSH` | Shown in the console and the backoffice card, e.g. `ssh -L 9090:127.0.0.1:9090 ubuntu@<vps>`. |

That is every agent variable the compose passes through. The agent's other settings (schedule, paths, WAL caps, retention, ops bucket name) keep their defaults on prod; the complete list with defaults is in the [backup agent README](../infrastructure/backup-agent/README.md#environment).

---

## GitHub Actions secrets and variables for CD

After CI passes on `main`, [staging.yml](../.github/workflows/staging.yml) runs e2e and then CD, one run at a time, for the newest commit CI built. It skips both when nothing that ships changed since the commit prod reports in `X-App-Version`. The `paths` list in [deploy-gate.sh](../infrastructure/scripts/deploy-gate.sh) says what ships, and why. When that header can't be read, it deploys. A manual `workflow_dispatch` of cd.yml still deploys any tag ([task 84](../tasks/completed/84-skip-deploy-without-stack-changes.md)).

CD ([cd.yml](../.github/workflows/cd.yml)) watches prod for 15 minutes after each deploy and redeploys the previous tag on failure ([task 44](../tasks/completed/44-auto-rollback.md)). A failed watch leaves the run red, so the alert is GitHub's failed-workflow email. Repository settings → Secrets and variables → Actions. Everything except `DOKPLOY_*` is optional: without it, that check is skipped with a warning.

| Name | Kind | Used for |
| --- | --- | --- |
| `DOKPLOY_API_KEY`, `DOKPLOY_URL`, `DOKPLOY_COMPOSE_ID` | secret (`production` environment) | Deploy and rollback redeploy. |
| `SMOKE_USER`, `SMOKE_PASSWORD` | secret | Admin login of "Smoketest Friskole" (fake data only) for the read-only smoke test. |
| `ELMAHIO_LOG_ID` | variable | elmah.io log the API writes to. |
| `ELMAHIO_DEPLOYMENT_API_KEY` | secret | elmah.io key with only *Deployments – Write*: one deployment per deploy and rollback. |
| `ELMAHIO_READ_API_KEY` | secret | elmah.io key with only *Messages – Read*: the error spike check. |
| `ELMAH_MIN_ERRORS`, `ELMAH_SPIKE_FACTOR` | variable | Spike threshold: fail when errors for the new version exceed `max(min, factor × baseline)`. Default 10 and 5. |

---

## Frontend

The app (`web/`, on `app.skoleoverblikket.dk`) is a static SPA served by nginx. The Keycloak URL is baked in at build time and can be overridden when the container starts. The marketing site (`site/`, on `skoleoverblikket.dk`) takes no variables: its links to the app default to `https://app.skoleoverblikket.dk` (`PUBLIC_APP_URL` at build time; the dev stack sets `http://localhost:5173`).

| Variable            | When | Description |
| ------------------- | ---- | ----------- |
| `VITE_KEYCLOAK_URL` | build | Keycloak base URL — no trailing slash, no realm path. CI builds the published image with `https://auth.skoleoverblikket.dk`. See [web/.env.example](../web/.env.example). |
| `KEYCLOAK_URL`      | container start | Optional. Overrides `VITE_KEYCLOAK_URL` without a rebuild: [web/runtime-config.sh](../web/runtime-config.sh) writes it to `/env.js`. Prod leaves it unset. The e2e staging stack sets it to `http://localhost:8080`. |

### Maintenance page during deploys

While a container is replaced, Traefik sends `skoleoverblikket.dk` and `auth.skoleoverblikket.dk` to the `maintenance` service (router priority 1, below the others) instead of answering 404. Every response is a 503 with an `X-Maintenance` header:

- A page load gets the `maintenance-page` config in [docker-compose.prod.yml](../infrastructure/docker/docker-compose.prod.yml), which polls and reloads once the site is back.
- A tab that is already open holds its API calls behind a "Vi opdaterer" notice and carries on afterwards ([web/src/api/outage.ts](../web/src/api/outage.ts)). Calls the maintenance service answered are always resent, because the API never saw them. A failed token refresh waits for Keycloak instead of logging out.

Both that page and its nginx config are inlined into the compose file as `configs.content`, which needs Docker Compose 2.23.1 or newer on the server. To change the page, edit it there. Compose interpolates `configs.content` too, so a literal `$` is written `$$`.

---

## Generating secrets

```bash
# ObjectStorage_PresignedUploadSigningKey — 32 random bytes as base64
openssl rand -base64 32

# Or with PowerShell
[Convert]::ToBase64String((1..32 | ForEach-Object { Get-Random -Maximum 256 }))
```
