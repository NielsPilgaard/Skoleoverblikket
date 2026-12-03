---
name: grafana
description: Push Skoleoverblikket's Grafana Cloud alert rules, contact point and dashboards from the repo with the Grafana MCP tools. USE THIS SKILL when the user says 'update grafana', 'push the alerts', 'change an alert rule', 'add an alert', 'update a dashboard', 'sync grafana', or after editing infrastructure/grafana/.
---

The repo is the source of truth: [infrastructure/grafana/](../../../infrastructure/grafana/). Edit there, then push with the Grafana MCP tools (`mcp__grafana__*`; load them with ToolSearch). Grafana Cloud has no file provisioning, so everything goes through the HTTP provisioning API.

The stack is `minimoeder.grafana.net` and other products share it. Only touch the folder `skoleoverblikket` (uid) and the contact point `Skoleoverblikket` (uid `skoleoverblikket-email`).

## Never

- **Never write the notification policy tree** (`PUT /api/v1/provisioning/policies`). It replaces the whole tree, including the other products' routing. Rules route through their own `notification_settings.receiver` instead.
- **Never put the alert email address in the repo.** It is public. The address lives only in the Grafana contact point.
- Never push a rule without `notification_settings: {"receiver": "Skoleoverblikket"}`. It would evaluate but email nobody. `rule_groups.py` refuses.

## Alert rules

1. Edit `infrastructure/grafana/alert-rules.json`. Keep the export format (`"folder": "Skoleoverblikket"`, `keepFiringFor`) so it still works with file provisioning on a self-hosted Grafana. Every rule needs `labels.service = "skoleoverblikket"` and `notification_settings`.
2. If a query is new or changed, run it first (`query_prometheus` / `query_loki_logs`, or `grafana_api_request` GET `/api/datasources/proxy/uid/grafanacloud-prom/api/v1/query?query=...`). A rule with `noDataState: Alerting` on a series that doesn't exist fires right away.
3. Build the request bodies:

   ```sh
   python -I infrastructure/grafana/rule_groups.py <scratchpad>/grafana
   ```

4. For each changed group, `grafana_api_request` with:
   - `method: PUT`
   - `endpoint: /api/v1/provisioning/folder/skoleoverblikket/rule-groups/<group>`
   - `headers: {"X-Disable-Provenance": "true"}`, which keeps the rules editable in the UI
   - `body`: the file's contents
   - `jq: {title, n: (.rules|length)}`

   This upserts the whole group. A rule that is missing from the body is **deleted**. To delete a group: `DELETE` on the same endpoint.
5. Check that every rule routes:

   ```
   GET /api/v1/provisioning/alert-rules/export?folderUid=skoleoverblikket&format=json
   jq: [.groups[] | {name, rules: [.rules[] | {uid, r: .notification_settings.receiver}]}]
   ```

If someone changed a rule in the Grafana UI, export it first (same GET, without `jq`) and copy the change into `alert-rules.json` before you push. Otherwise your push overwrites it.

## Contact point

Check it with `alerting_manage_routing` `get_contact_point`, `contact_point_title: Skoleoverblikket`. If it's missing (a new stack), ask the user for the address and create it with `alerting_routing_write`: `create_contact_point`, name `Skoleoverblikket`, type `email`, uid `skoleoverblikket-email`, `settings: {"addresses": "<address>"}`. To test delivery, use **Alerting → Contact points → Skoleoverblikket → Test** in the UI.

## Dashboards

1. Edit `infrastructure/grafana/build_dashboards.py`, then run `python -I infrastructure/grafana/build_dashboards.py`. Never hand-edit `dashboards/*.json`.
2. For each changed file, call `update_dashboard` with the generated JSON, folder uid `skoleoverblikket`, `overwrite: true`. The `uid` stays the same, so links keep working.

UI tweaks are lost on the next push. Copy them into `build_dashboards.py` first.

Background (datasource UIDs, why request counts come from Loki): [infrastructure/grafana/README.md](../../../infrastructure/grafana/README.md).
