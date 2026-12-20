---
title: 'Restore runbook'
description: >-
  What to do when data is lost or the database is broken, written for 3 a.m.
  Step 1 is always the backup console over an SSH tunnel. Covers the restore
  wizard, going live by swapping the A/B data volumes, the post-restore
  checklist, WAL gaps, S3 outages, a lost VPS, the DPA's 14-day limit, and
  the off-site copy at Scaleway (setup and restore).
status: 'Living'
purpose: 'The incident runbook for the database and its backups (tasks 53, 54, 60).'
---

# Restore runbook

## TL;DR

1. Open the backup console: `pwsh scripts/backup-console.ps1 <user>@<vps>`.
2. **Restore** → pick a point → type the spare volume's name → wait for the checks.
3. Type the name again and click **Go live**, then **Redeploy** the compose app in Dokploy.
4. Work through the checklist the console shows, including the GDPR assessment within 72 hours.

Never delete a `skoleoverblikket-pgdata-*`, `skoleoverblikket-pg-control` or `skoleoverblikket-wal-receive` volume, and never run `docker compose down -v`. They are the database.

How it works: [postgres-backup-agent](adr/postgres-backup-agent.md). Environment: [DEPLOYMENT.md](DEPLOYMENT.md).

> Until the task [54](../tasks/completed/54-move-vps.md) cutover, prod Postgres is still a Dokploy Database resource with daily `pg_dump` backups. Restore those with Dokploy's restore button into a **new** database, never over the broken one.

## 1. Open the console (step 1 of every incident)

The console runs in the `backup-agent` container. It doesn't need Keycloak, the API or the app database, so it works when they're down.

```bash
pwsh scripts/backup-console.ps1 <user>@<vps>
```

It reads the access link from the agent over SSH, opens the tunnel and opens the link in your browser. Keep the window open; Ctrl+C closes the tunnel. Set `BACKUP_CONSOLE_SERVER=<user>@<vps>` once and run it with no arguments. If 9090 is taken (a local `aspire run`), add `-LocalPort 9091`.

Or from the Aspire dashboard: with `BACKUP_CONSOLE_SERVER` set (env var or AppHost user secret), `aspire run` adds `prod-backup-console`. Start it to open the tunnel on 9091, then use its commands: "Open console", "pgBackRest info", "Agent logs" and "Expire old backups" (asks first). See [ProdBackupConsole.cs](../infrastructure/aspire/Skoleoverblikket.AppHost/ProdBackupConsole.cs).

Without the script:

```bash
ssh -L 9090:127.0.0.1:9090 <user>@<vps>
# on the VPS, in that session:
docker exec $(docker ps -qf label=com.docker.compose.service=backup-agent) cat /var/lib/backup-agent/console-link
```

The link (`http://localhost:9090/access?key=…`) sets a cookie for 12 hours. The key lives in the agent's volume, so only someone with a shell on the VPS can read it.

| Page | Use it for |
|---|---|
| Overview | "Data secured X min ago", newest backup, oldest restore point, slot, disk, heartbeats |
| Backups | What can be restored (per timeline), every backup, WAL gaps, "Back up now", "Verify now" |
| Drills | Drill history and RTO trend, "Drill now", log the quarterly manual drill |
| Deleted schools | Schools deleted in the last 14 days that a restore would bring back |
| Restore | The restore wizard, the go-live steps, the post-restore checklist, deleting the old volume |
| History | Every run, action and event (also in the ops bucket under `history/`) |

**The console doesn't load:** the agent is down. `docker ps -a | grep backup-agent`, `docker logs <container>`, then redeploy the compose app in Dokploy. Postgres keeps running without the agent; WAL waits in the replication slot for up to 4 GB.

## 2. Decide the scope

- **The whole database is wrong** (bad migration, broken disk, mass deletion): §3–§5. App and Keycloak come back to the same point in time.
- **One school deleted something:** §7. Never roll every school back for one school's mistake.
- **Uploaded files:** the nightly encrypted off-site copy (§15). Files uploaded since last night exist only in the files bucket.
- **OVH is gone, or the OVH repo is broken:** restore from the off-site copy (§15).

## 3. Restore with the wizard

**Restore** in the console:

1. Pick the point: a time (Copenhagen time), "Just before a migration" (stops just before the transaction that applied it), or "Full backup as-is". Times outside the restorable ranges are refused; a WAL gap splits the ranges.
2. Leave "Re-delete schools deleted after this point" ticked. It backdates the deletion warning of schools deleted after the point, on the restored copy, so `SchoolRetentionJob` deletes them again on its first pass instead of emailing them a new warning.
3. Type the spare volume's name and start. The wizard wipes the spare volume, runs `pgbackrest restore` into it, starts a temporary Postgres on it inside the agent, runs the drill checks and stops it again. The live volume is never touched: the agent asks Postgres which directory it runs on and only writes to the other one.
4. Read the summary: the checks, rows per table against live, latest migration, Keycloak users, the time recovery actually reached, and the resurrected schools.

If live Postgres is down, the comparisons with live are skipped and marked "—". That's expected in a real incident.

## 4. Go live (swap the A/B volumes)

1. Under the summary, type the spare volume's name and click **Go live**. If a check failed, read it first: tick the box to go live anyway (in a real incident live may be worse). The agent writes the spare's letter to `/pg-control/active`, and the header shows "pgdata-b live on redeploy".
2. In Dokploy, **Redeploy** the compose app. No environment variables to change, nothing to scale down: Redeploy recreates every container. Postgres starts on the restored volume (a new timeline), and the API and Keycloak restart with it, so no stale caches.
3. The agent notices the new live volume, creates a new replication slot, takes a full backup at once and shows the checklist (§5).

Changed your mind before redeploying: **Cancel** on the banner. To undo after going live: **Switch back** under "Old volume" on the Restore page, then Redeploy again. The old volume was never written to.

If Postgres won't start after the redeploy and its log says `select-volume: /pgdata/b is empty`, the marker names a volume without a database. Switch back (or Cancel) and redeploy.

## 5. After go-live

The console's **Restore** page shows the checklist; each tick goes to history:

- **Stripe:** resend webhook events since the restore point (Dashboard → Developers → Webhooks, or `stripe events resend`). Events are kept 30 days.
- **Resurrected schools:** check they're gone again a few minutes after the API started (Deleted schools, API logs from `SchoolRetentionJob`).
- **Smoke test** with the smoke tenant: login, schema, ugeplan, a file. Never log in as a real school user.
- **elmah.io:** no new errors.
- **GDPR:** §6.
- **Old volume:** it keeps the pre-restore database for forensics. Delete it with "Delete old volume" once you're done, at the latest after 14 days (DPA). The console warns after 7.

## 6. GDPR

Lost data is a personal data breach (availability). Assess within 72 hours whether Datatilsynet must be notified. As data processor we notify the affected schools without undue delay (DPA). Write down what was lost (the window between the restore point and the incident) and which schools wrote data in it.

## 7. One school's mistake

Restore to the spare volume with the wizard (§3) but **don't go live**. Then read that school's rows from the spare (the console names it; `pgdata-b` here) with a throwaway Postgres that has no network, on the VPS:

```bash
docker run --rm -d --name restore-read --network none \
  -e PGDATA=/var/lib/postgresql/data -v skoleoverblikket-pgdata-b:/var/lib/postgresql/data postgres:18
docker exec -it restore-read psql -U postgres -d skoleoverblikket
# \copy (SELECT * FROM "Classes" WHERE "TenantId" = '<school id>') TO '/tmp/classes.csv' CSV HEADER
docker stop restore-read
```

Insert the rows into live by hand. The files stay on the VPS; never copy them to a laptop or GitHub. A per-school export from a point in time is task 60 Phase D.

## 8. WAL gap (lost slot)

If the agent falls more than 4 GB behind (agent down for long, S3 down past the agent's own 4 GB buffer), Postgres drops the slot and keeps running. The console goes red: "WAL gap". A point-in-time restore can't cross the gap.

The agent recovers by itself: new slot, streaming again, full backup requested. If that backup can't run, fix the cause and click **Back up now** (full). The gap closes with that backup. Restores into the gap can only go to the last backup before it.

## 9. The repo or S3 is down

`archive-push` fails and "Not pushed yet" grows on the overview. Up to 4 GB waits on the agent's `wal-receive` volume, then the agent pauses and Postgres holds up to 4 GB more in the slot, then §8. Fix the endpoint or keys in Dokploy (`PGBACKREST_REPO1_*`) and redeploy the agent. Everything waiting is pushed, oldest first, with no gap.

Scaleway down (the off-site repo) is milder: the OVH repo carries on, and WAL for the off-site repo waits in its own queue (2 GB). Past that the oldest is dropped and the console shows an off-site gap, which the next off-site full backup closes. Nothing to do unless it lasts more than a day.

## 10. The VPS is gone

The agent image restores without anything from the old box. On a new VPS with Docker:

```bash
docker run -d --name backup-agent -p 127.0.0.1:9090:9090 \
  --label com.docker.compose.service=backup-agent \
  -v skoleoverblikket-pgdata-a:/pgdata/a -v skoleoverblikket-pgdata-b:/pgdata/b \
  -v skoleoverblikket-pg-control:/pg-control \
  --env-file agent.env \
  ghcr.io/nielspilgaard/skoleoverblikket-backup-agent:<tag>
```

`agent.env` holds the `PGBACKREST_REPO1_*` values (endpoint, bucket, keys, cipher pass) and the `OpsBucket__*` keys from the password manager. Open the console (§1); it shows Postgres as down, which is right, and treats `pgdata-a` as live, so the wizard restores into `pgdata-b`. Restore, click Go live (it writes `b` to the marker), stop this container, create the volumes that don't exist yet ([DEPLOYMENT.md](DEPLOYMENT.md#self-hosted-postgres-and-the-backup-agent); `docker volume create` leaves existing ones alone), then install Dokploy and deploy the compose app with `COMPOSE_PROFILES=selfhosted-db` ([task 54](../tasks/completed/54-move-vps.md#later-bigger-vps) lists everything else to recreate). Postgres starts on `pgdata-b`. Without the cipher pass the backups are unreadable.

If the OVH repo is gone too (OVH account or region lost), restore from the off-site copy instead: §15, "Restore the database from it".

## 11. A backup is older than 14 days

The console flags it red (DPA). Normally `expire` after each daily full keeps the oldest at 13–14 days. If fulls keep failing, the oldest data just gets older. Fix the backup first. If no new full can be taken, the DPA wins: expire the stale backups by hand and log it in the console's history, knowing that leaves nothing to restore until the next full succeeds.

```bash
docker exec $(docker ps -qf label=com.docker.compose.service=backup-agent) pgbackrest --stanza=main expire --set=<label>
```

## 12. The agent says the live database has another system-id

The live cluster isn't the one the repo knows, e.g. it was re-initialized empty. Stop and don't delete anything: check which volume `/pg-control/active` names (`docker exec <postgres container> cat /pg-control/active`) and that it's the one you meant. If a new cluster is intended, point the agent at a new repo path (`PGBACKREST_REPO1_PATH`), remove `/var/lib/backup-agent/state.json` in the agent and redeploy it. The old path keeps the old backups until you delete them (within 14 days, DPA).

## 13. After a `pg_restore` into a new cluster

The agent reads two app tables, granted by a migration. A database loaded with `pg_restore` (the task 54 cutover) doesn't get that grant. Run once in the app database:

```sql
GRANT SELECT ON "SchoolDeletionRecords", "__EFMigrationsHistory" TO backup_agent;
```

## 14. Where things live

| Thing | Where |
|---|---|
| Live and spare database | Docker volumes `skoleoverblikket-pgdata-a` / `-b`; `/pg-control/active` (volume `skoleoverblikket-pg-control`) says which one Postgres starts on |
| WAL not yet in the repo | Docker volume `skoleoverblikket-wal-receive` |
| Backups (encrypted) | pgBackRest repo bucket at OVH (`PGBACKREST_REPO1_S3_BUCKET`) |
| Off-site copy (encrypted): backups, WAL, uploaded files | Scaleway bucket `skoleoverblikket-offsite` (`Offsite_S3Bucket`): `pgbackrest/` and `files/` (§15) |
| Status, history, deleted-schools ledger | Ops bucket `skoleoverblikket-ops` (`status.json`, `history/`, `ledger.json`, `migrations.json`) |
| Console access key, agent state | Docker volume `skoleoverblikket-backup-agent-state` |
| Secrets (S3 keys, cipher passes, files crypt password and salt, role passwords) | Dokploy env and the password manager. Print the three off-site secrets and the OVH cipher pass too: without them the copies are unreadable |
| Measured restore times | Console → Drills (weekly drills and the quarterly manual drill) |

## 15. Off-site copy (Scaleway)

A second copy at Scaleway (Paris), so a fire at OVH or a lost OVH account doesn't lose the schools' data (task [53](../tasks/53-restore-drill.md) Phase 2). Everything in it is encrypted before it leaves the VPS. How it works: [the agent's README](../infrastructure/backup-agent/README.md#off-site-copy).

| What | How it gets there | How fresh |
|---|---|---|
| Database (app and Keycloak) | pgBackRest repo2 under `pgbackrest/`: every WAL segment after it reaches OVH, plus a full backup at 03:00 | Seconds behind OVH. Point-in-time restore over the last 12 days |
| Uploaded files | rclone sync of the files bucket into `files/` at 03:00, names and contents encrypted (rclone `crypt`). A file deleted at OVH stays as an old version for 12 days | Last night |

The weekly drill restores from the off-site repo and compares 20 random files, so a lost key or a broken copy shows within a week. The console's overview has an "Off-site copy" card, and **Backups → Copy off-site now** runs the nightly job by hand.

### Set it up (once)

The checklist is in [manual-steps.md](../infrastructure/vps/manual-steps.md#off-site-copy-at-scaleway-task-53). [scaleway-offsite-bucket.ps1](../scripts/scaleway-offsite-bucket.ps1) does steps 1–4 and 6, and [ovh-backup-buckets.ps1](../scripts/ovh-backup-buckets.ps1) step 5. Both write into `~/.skoleoverblikket/prod/backup.env`. What they set, and why:

1. **Bucket.** `skoleoverblikket-offsite` in `fr-par` with **Object Lock**, which also turns on versioning. It gets a Scaleway project of its own, because IAM permissions cover a whole project.
2. **Object Lock default retention:** Compliance, 13 days. Nobody, us included, can delete an object version for 13 days after it was written. Someone who takes over the VPS can't wipe the copy. Scaleway's console can't set a default retention, only the S3 API can.
3. **Lifecycle rules**, so deleted data really goes within the DPA's 14 days: prefix `pgbackrest/`: delete noncurrent versions after 1 day. Prefix `files/`: delete noncurrent versions after 12 days. Both: abort incomplete multipart uploads after 1 day. The off-site repo keeps 12 days (`repo2-retention-full=12`), so a backup is 12–13 days old when pgBackRest removes it, and its noncurrent version goes a day later: at most 14 days. A file deleted at OVH leaves the copy at the next sync (within a day) and is gone 12 days after that. If Scaleway doesn't keep these rules, stop: the DPA promise depends on them.
4. **Key.** An IAM application for the agent with an API key that can read, write and delete objects in this project only. A bucket policy narrows it further: Scaleway's `ObjectStorageObjectsWrite` permission also allows changing the bucket's Object Lock settings, and the policy leaves that out, along with deleting versions. Scaleway's policies only allow (a `Deny` does nothing), so whoever isn't listed has no access, the owner included.
5. **Read-only key for the files bucket** at OVH (Object Storage → Users), allowed to read the files bucket only.
6. **Secrets:** `openssl rand -base64 48` three times: the off-site cipher pass, the files crypt password and the files crypt salt. Not the same as the OVH cipher pass. Password manager, and on paper with the OVH cipher pass.
7. **Heartbeat:** a Healthchecks.io check "Off-site copy", period 1 day, grace 3 hours. Its ping URL goes in `Heartbeats_Offsite`.
8. **Dokploy env** ([DEPLOYMENT.md](DEPLOYMENT.md#self-hosted-postgres-and-the-backup-agent)), then redeploy:

   ```text
   Offsite_S3Endpoint=s3.fr-par.scw.cloud
   Offsite_S3Region=fr-par
   Offsite_S3Bucket=skoleoverblikket-offsite
   Offsite_S3Key=<step 4>
   Offsite_S3KeySecret=<step 4>
   Offsite_CipherPass=<step 6>
   Offsite_FilesSourceServiceUrl=https://s3.rbx.io.cloud.ovh.net
   Offsite_FilesSourceRegion=rbx
   Offsite_FilesSourceBucket=skoleoverblikket
   Offsite_FilesSourceAccessKey=<step 5>
   Offsite_FilesSourceSecretKey=<step 5>
   Offsite_FilesCryptPassword=<step 6>
   Offsite_FilesCryptSalt=<step 6>
   Heartbeats_Offsite=<step 7>
   ```

9. **Check.** The agent creates the off-site stanza and runs the first off-site copy at once. The overview's "Off-site copy" card should show a full backup and files within minutes. Then **Drills → Drill now**: the target ends in "(off-site repo)" and every check is green.

### Restore the database from it

The restore wizard reads the main repo. When OVH is gone, make the off-site repo the main repo: in the agent's env (Dokploy, or `agent.env` in §10) put the off-site values under the `PGBACKREST_REPO1_*` names, with the **off-site** cipher pass, and empty `Offsite_S3Bucket` (that switches the off-site copy off; leave the other `Offsite_*` values, the files restore below reads them). Both repos use the path `/pgbackrest` and stanza `main`, so the agent can't tell the difference. Then §3–§5 as usual. The ops bucket is at OVH too: without it the deleted-schools list is empty, so check deletions by hand (§5). New backups and WAL now go to Scaleway; put the OVH values back once OVH works again, and take a full backup.

To look at the off-site repo without changing anything:

```bash
docker exec $(docker ps -qf label=com.docker.compose.service=backup-agent) sh -c \
  'unset $(env | grep -o "^PGBACKREST_REPO1_[A-Z0-9_]*"); PGBACKREST_CONFIG=/etc/pgbackrest/pgbackrest-offsite.conf \
   PGBACKREST_REPO2_S3_ENDPOINT="$Offsite__S3Endpoint" PGBACKREST_REPO2_S3_REGION="$Offsite__S3Region" \
   PGBACKREST_REPO2_S3_BUCKET="$Offsite__S3Bucket" PGBACKREST_REPO2_S3_KEY="$Offsite__S3Key" \
   PGBACKREST_REPO2_S3_KEY_SECRET="$Offsite__S3KeySecret" PGBACKREST_REPO2_CIPHER_PASS="$Offsite__CipherPass" \
   pgbackrest --stanza=main info'
```

### Restore uploaded files from it

Inside the agent container (`docker exec -it <agent> bash`), define the remotes from the agent's own env. After the database failover above, `Offsite__S3Bucket` is empty and the bucket name is in `PGBACKREST_REPO1_S3_BUCKET`; the first line picks whichever is set:

```bash
bucket="${Offsite__S3Bucket:-$PGBACKREST_REPO1_S3_BUCKET}"
export RCLONE_CONFIG=/dev/null \
  RCLONE_CONFIG_OFFSITE_TYPE=s3 RCLONE_CONFIG_OFFSITE_PROVIDER=Other RCLONE_CONFIG_OFFSITE_FORCE_PATH_STYLE=true \
  RCLONE_CONFIG_OFFSITE_ENDPOINT="https://$Offsite__S3Endpoint" RCLONE_CONFIG_OFFSITE_REGION="$Offsite__S3Region" \
  RCLONE_CONFIG_OFFSITE_ACCESS_KEY_ID="$Offsite__S3Key" RCLONE_CONFIG_OFFSITE_SECRET_ACCESS_KEY="$Offsite__S3KeySecret" \
  RCLONE_CONFIG_OFFSITECRYPT_TYPE=crypt RCLONE_CONFIG_OFFSITECRYPT_REMOTE="offsite:$bucket/files"
export RCLONE_CONFIG_OFFSITECRYPT_PASSWORD="$(printf %s "$Offsite__FilesCryptPassword" | rclone obscure -)" \
  RCLONE_CONFIG_OFFSITECRYPT_PASSWORD2="$(printf %s "$Offsite__FilesCryptSalt" | rclone obscure -)"
rclone lsf offsitecrypt:files/<school id>/      # decrypted listing, same keys as the files bucket
```

- **Everything back** (a new files bucket, or the old one emptied): define a `TARGET` remote the same way with a key that can write the files bucket, then `rclone copy offsitecrypt: target:<files bucket> --s3-upload-cutoff=0`. Never `sync` in that direction.
- **One file deleted before last night's sync:** it's an old version in `files/` for 12 days. `rclone cryptdecode --reverse offsitecrypt: files/<school id>/<file id>.<ext>` gives its encrypted name; restore that version in the Scaleway console, then copy it back as above.
- Uploads since the last sync aren't in the copy.

### What we've promised about it

Since version 1.2 the DPA says that the database and uploaded files are backed up daily, that backups are encrypted with a copy at a second EU provider, and that no copy is older than 14 days (§5 and §10). Changing the provider, the encryption or the retention means changing the agreement: bump `DPA_VERSION` and `CurrentVersion`.
