"""Turn alert-rules.json (Grafana's export format) into request bodies for
PUT /api/v1/provisioning/folder/skoleoverblikket/rule-groups/<group>.

    python infrastructure/grafana/rule_groups.py <out-dir>

Writes <out-dir>/<group>.json per group. Standard library only.
"""

import json
import sys
from pathlib import Path

FOLDER_UID = "skoleoverblikket"
RECEIVER = "Skoleoverblikket"

out = Path(sys.argv[1])
out.mkdir(parents=True, exist_ok=True)
doc = json.loads((Path(__file__).parent / "alert-rules.json").read_text(encoding="utf-8"))

for group in doc["groups"]:
    rules = []
    for r in group["rules"]:
        receiver = r.get("notification_settings", {}).get("receiver")
        if receiver != RECEIVER:
            sys.exit(f"{r['uid']}: notification_settings.receiver must be {RECEIVER!r}, or the alert reaches nobody")
        rule = {
            "uid": r["uid"],
            "title": r["title"],
            "orgID": group.get("orgId", 1),
            "folderUID": FOLDER_UID,
            "ruleGroup": group["name"],
            "condition": r["condition"],
            "data": r["data"],
            "noDataState": r["noDataState"],
            "execErrState": r["execErrState"],
            "for": r.get("for", "0s"),
            "annotations": r.get("annotations", {}),
            "labels": r.get("labels", {}),
            "isPaused": r.get("isPaused", False),
            "notification_settings": r["notification_settings"],
        }
        if "keepFiringFor" in r:
            rule["keep_firing_for"] = r["keepFiringFor"]
        rules.append(rule)

    seconds = {"s": 1, "m": 60, "h": 3600}
    interval = int(group["interval"][:-1]) * seconds[group["interval"][-1]]
    body = {"title": group["name"], "interval": interval, "rules": rules}
    path = out / f"{group['name']}.json"
    path.write_text(json.dumps(body, separators=(",", ":"), ensure_ascii=False), encoding="utf-8")
    print(f"{path}  ({len(rules)} rules)")
