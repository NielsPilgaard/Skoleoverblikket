# VPS manual steps

What only a person can do (OVH, Dokploy, GitHub, Grafana). Open items first; delete an item once it's done.

## Open

1. **Close port 3000** (the Dokploy panel over plain HTTP). Check that the `DOKPLOY_URL` secret in the GitHub `production` environment is the panel's HTTPS domain, then Dokploy → Settings → Web Server → **Disable access via ip:port**. Afterwards `harden.sh` must list no Docker-published ports.
2. **OVH Edge Network Firewall**, optional: allow only 22, 80 and 443, plus replies to the server's own traffic (established TCP, DNS). An extra layer only: it doesn't filter IPv6 or other OVH servers.

## Move the databases into compose (task 54)

[scripts/prod-db.ps1](../../scripts/prod-db.ps1) moves the two Dokploy databases into one Postgres server in `docker-compose.prod.yml`, with the backup agent. These are the steps it can't do; the full checklist is [task 54](../../tasks/completed/54-move-vps.md).

**Before:**

1. Every developer: `pwsh scripts/nuke.ps1` before the next `aspire run` (deletes local dev data). The dev database moves to Postgres 18 too, which can't start on the old data.
2. Rehearse on the local fake prod: `local-up`, `prepare -Apply`, `rehearse -Apply`, `cutover -Apply`, `rollback -Apply`, `local-down`.
3. OVH Object Storage: `pwsh scripts/ovh-backup-buckets.ps1`, then with `-Apply`. It creates the pgBackRest and `skoleoverblikket-ops` buckets, a user and key per bucket, the 400-day lifecycle rule on `history/`, checks each key reaches only its bucket, and writes the keys into `backup.env`. Needs an OVH API application once (the script says how).
4. Heartbeats: **done**. Four checks on Healthchecks.io (WAL, backup, drill, verify), their ping URLs in `backup.env` with `Heartbeats_Provider=Ping`. Rebuilding them: [task 83](../../tasks/completed/83-healthchecks-heartbeats.md).
5. In the terminal that runs the script: `$env:DOKPLOY_URL` = the panel's HTTPS domain, `$env:DOKPLOY_API_KEY` = a key from Dokploy → Settings → Profile → API.
6. `pwsh scripts/prod-db.ps1 prepare -Prod debian@<vps> -Apply` writes `~/.skoleoverblikket/prod/backup.env` and stops before it changes anything on the server. Step 3 fills it in.

**The move.** Each step first without `-Apply`, read it, then with:

1. `status -Prod debian@<vps>`
2. `prepare -Prod debian@<vps> -Apply`: a normal deploy. The new Postgres starts empty; the app stays on the old databases.
3. `rehearse -Prod debian@<vps> -Apply`: copies, compares, drops. Note the time.
4. The day before, tell the schools' admins: "Skoleoverblikket er utilgængeligt lørdag kl. 21–22 pga. vedligeholdelse."
5. `cutover -Prod debian@<vps> -Apply`, outside school hours, nothing being merged to `main`. If it stops half-way, run it again, or `rollback -Prod debian@<vps> -Apply`.

**After:**

1. Log in on skoleoverblikket.dk, open a schema, download a file. elmah.io: no new errors.
2. `pwsh scripts/backup-console.ps1 debian@<vps>`: green, WAL under 15 minutes old, all four heartbeats in.
3. Stripe → Developers → Webhooks: resend deliveries that failed during the window.
4. GitHub `production` environment: delete the `DATABASE_URL` secret. It has lived in CI; treat the old password as leaked.
5. `pwsh scripts/prod-db.ps1 keycloak -Prod debian@<vps> -AdminUser <your master admin>`, then with `-Apply` (stop a local Keycloak first; it uses port 8180 too). Log in as superadmin in a private window: it must ask you to set up the app (task 64).
6. Move `~/.skoleoverblikket/prod` into the password manager, then delete it. Without the backup cipher in it, the backups can't be read.
7. After 7 days without a rollback: delete the two old Dokploy databases and their volumes (personal data) and log the date in task 54. Then the PR that removes the `selfhosted-db` profile (task 54 step 13), and delete `COMPOSE_PROFILES` in Dokploy.

## Off-site copy at Scaleway (task 53)

The backup agent copies the database and uploaded files, encrypted, to Scaleway once these settings exist. Until then the console shows "Off-site copy not set up". Full steps with the exact settings: [RESTORE.md §15](../../docs/RESTORE.md#15-off-site-copy-scaleway).

1. Scaleway console: an API key for your own user (IAM → API keys). With it in `$env:SCW_ACCESS_KEY` and `$env:SCW_SECRET_KEY`: `pwsh scripts/scaleway-offsite-bucket.ps1`, then with `-Apply`. It creates a project, the bucket with Object Lock and lifecycle rules, the agent's key and the three encryption secrets, checks what each key can do, and writes the settings into `~/.skoleoverblikket/prod/backup.env`. If it stops at the lifecycle rules, stop too: the DPA's 14-day promise depends on them.
2. Delete that API key in the Scaleway console. The agent has its own.
3. Save `Offsite_CipherPass`, `Offsite_FilesCryptPassword` and `Offsite_FilesCryptSalt` from `backup.env` in the password manager and on paper, next to the OVH cipher pass. Without them the copy can't be read.
4. OVH: `pwsh scripts/ovh-backup-buckets.ps1`, then with `-Apply`. It adds a read-only user for the uploaded-files bucket and writes its key into `backup.env`. The other users already exist and stay as they are.
5. Healthchecks.io: a check "Off-site copy", period 1 day, grace 3 hours. Its ping URL is `Heartbeats_Offsite`.
6. Dokploy → the compose's environment: the `Offsite_*` lines from `backup.env`, and `Heartbeats_Offsite` ([RESTORE.md §15](../../docs/RESTORE.md#15-off-site-copy-scaleway) step 8).
7. Set the `backup-agent` image tag in [docker-compose.prod.yml](../docker/docker-compose.prod.yml) to the merge commit's sha (a PR), and deploy.
8. Check: `pwsh scripts/backup-console.ps1 debian@<vps>`. The overview's "Off-site copy" card shows a full backup and files within minutes. Then **Drills → Drill now**: the target ends in "(off-site repo)" and every check is green.
9. After the first upload: update the DPA security section ("backups are encrypted and stored with a second EU provider") and bump `DPA_VERSION` and `CurrentVersion` (an agent can do this PR).
10. Scaleway billing: an alert at 60 GB (free tier is 75 GB).
11. Once: delete a test file in the files bucket and confirm it is still at Scaleway. (The script in step 1 has already checked that nobody can delete a locked version.)

## New server only

Done on the current VPS. For the next one, in order:

1. Check OVH KVM console access (your way in if SSH breaks). Paste your SSH public key, and a second one from another device, into the OVH order form.
2. Grafana Cloud: an access policy with only `metrics:write` and `logs:write`, a token, and the Prometheus and Loki push URLs and user numbers. `harden.sh` asks for them.
3. Before installing Dokploy, with a second SSH session open: `scp infrastructure/vps/harden.sh debian@<vps>:` and `ssh -t debian@<vps> sudo LOCK_SSH=yes bash harden.sh`. Test a new login before closing the second session; reboot if it says so.
4. Dokploy: 2FA on the admin user, a domain with HTTPS for the panel, **Disable access via ip:port**, no database with an External Port, and Dokploy's Docker cleanup off (it can delete the spare pgdata and drill volumes).
5. Check from outside: only 22, 80 and 443 answer (`nmap -Pn -p- <vps>`, `sudo nmap -Pn -sU --top-ports 200 <vps>`, again with `-6` if it has IPv6). Then the OVH Edge Network Firewall under Open. The Grafana host alerts pick up the new server by its `service` label.
6. After the first deploy, if the Keycloak database started empty (no restore): your master admin by hand ([DEPLOYMENT.md](../../docs/DEPLOYMENT.md#keycloak-admin-console)), then the realm, the superadmin and the smoke school from scripts ([DEPLOYMENT.md](../../docs/DEPLOYMENT.md#a-new-server-or-an-empty-keycloak-database)). The CD smoke test fails until the smoke school exists.
