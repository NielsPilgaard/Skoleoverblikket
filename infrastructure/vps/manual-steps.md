# VPS manual steps

What only a person can do (OVH, Dokploy, GitHub, Grafana). Open items first; delete an item once it's done.

## Open

1. **Close port 3000** (the Dokploy panel over plain HTTP). Check that the `DOKPLOY_URL` secret in the GitHub `production` environment is the panel's HTTPS domain, then Dokploy → Settings → Web Server → **Disable access via ip:port**. Afterwards `harden.sh` must list no Docker-published ports.
2. **Grafana alerts reach nobody yet.** Create the `Skoleoverblikket` email contact point and its notification policy ([Grafana README](../grafana/README.md)), then import the `skoleoverblikket-host` group from [alert-rules.json](../grafana/alert-rules.json). The four API rules already exist.
3. **OVH Edge Network Firewall**, optional: allow only 22, 80 and 443, plus replies to the server's own traffic (established TCP, DNS). An extra layer only: it doesn't filter IPv6 or other OVH servers.

## Move the databases into compose (task 54)

[scripts/prod-db.ps1](../../scripts/prod-db.ps1) moves the two Dokploy databases into one Postgres server in `docker-compose.prod.yml`, with the backup agent. These are the steps it can't do; the full checklist is [task 54](../../tasks/54-move-vps.md).

**Before:**

1. Merge the PR with the script. Then a PR that moves the `postgres` and `backup-agent` image pins in `docker-compose.prod.yml` to `sha-<that merge commit>`: until then they are the Postgres 17 images, which `prepare` refuses.
2. Every developer: `pwsh scripts/nuke.ps1` before the next `aspire run` (deletes local dev data). The dev database moves to Postgres 18 too, which can't start on the old data.
3. Rehearse on the local fake prod: `local-up`, `prepare -Apply`, `rehearse -Apply`, `cutover -Apply`, `rollback -Apply`, `local-down`.
4. OVH Object Storage: a pgBackRest bucket with its own read-write key; `skoleoverblikket-ops` with an agent key (read-write) and an API key (read-only), and a lifecycle rule deleting `history/` after 400 days.
5. elmah.io: four heartbeats (WAL every 30 minutes, backup daily, drill and verify weekly) and a key that can only write heartbeats.
6. In the terminal that runs the script: `$env:DOKPLOY_URL` = the panel's HTTPS domain, `$env:DOKPLOY_API_KEY` = a key from Dokploy → Settings → Profile → API.
7. `pwsh scripts/prod-db.ps1 prepare -Prod debian@<vps> -Apply` writes `~/.skoleoverblikket/prod/backup.env` and stops before it changes anything on the server. Fill the file in from 4 and 5.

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

## New server only

Done on the current VPS. For the next one, in order:

1. Check OVH KVM console access (your way in if SSH breaks). Paste your SSH public key, and a second one from another device, into the OVH order form.
2. Grafana Cloud: an access policy with only `metrics:write` and `logs:write`, a token, and the Prometheus and Loki push URLs and user numbers. `harden.sh` asks for them.
3. Before installing Dokploy, with a second SSH session open: `scp infrastructure/vps/harden.sh debian@<vps>:` and `ssh -t debian@<vps> sudo LOCK_SSH=yes bash harden.sh`. Test a new login before closing the second session; reboot if it says so.
4. Dokploy: 2FA on the admin user, a domain with HTTPS for the panel, **Disable access via ip:port**, no database with an External Port, and Dokploy's Docker cleanup off (it can delete the spare pgdata and drill volumes).
5. Check from outside: only 22, 80 and 443 answer (`nmap -Pn -p- <vps>`, `sudo nmap -Pn -sU --top-ports 200 <vps>`, again with `-6` if it has IPv6). Then items 2 and 3 under Open.
