"""Submit one synthetic job before a prearranged Muse scheduled check."""
import argparse
import json
from pathlib import Path
import time
from uuid import uuid4

import httpx


def run(root: Path, timeout: int) -> int:
    descriptor = json.loads((root / "descriptor.json").read_text())
    if descriptor.get("mode") != "scheduled":
        raise ValueError("Start an isolated trial with --scheduled")
    if time.time() + timeout + 40 >= descriptor["expires_at"]:
        raise ValueError("The trial grant must outlive the observation window")

    cfg=json.loads((root/"connection.json").read_text())
    path=f"/companion/v2/characters/{cfg['character_id']}"
    with httpx.Client(base_url="http://127.0.0.1:8005", timeout=5, trust_env=False) as c:
        def post(endpoint,payload):
            response=c.post(endpoint,json=payload)
            response.raise_for_status()
            return response.json()
        def get(endpoint):
            response=c.get(endpoint)
            response.raise_for_status()
            return response.json()
        device=post("/sync/pair",{"name":"Isolated Muse verification driver",
             "code":json.loads((root/"pairing.json").read_text())["code"]})
        c.headers["Authorization"]="Bearer "+device["token"]
        binding,conversation=uuid4().hex,uuid4().hex
        post(path+"/commit",{"batch_id":uuid4().hex,"operations":[
            {"op_id":uuid4().hex,"type":"create_binding","entity_id":binding,"expected_revision":0,
             "payload":{"purpose":"work","connection_id":cfg["connection_id"],"context_policy":"private_only"}},
            {"op_id":uuid4().hex,"type":"create_conversation","entity_id":conversation,"expected_revision":0,
             "payload":{"purpose":"work","binding_id":binding}}
        ]})
        def task(text):
            result=post(path+"/activities",{"op_id":uuid4().hex,"activity_id":uuid4().hex,
                 "conversation_id":conversation,"request":text})
            return path+"/activities/"+result["activity_id"]
        marker = "YUI_SCHEDULED_" + uuid4().hex
        queued_at = time.time()
        endpoint = task(f"Synthetic test. Compute 4+5 and report the result as {marker}_9.")
        activity_id = endpoint.rsplit("/", 1)[1]
        print(json.dumps({"queued_at": queued_at, "activity_id": activity_id}), flush=True)
        deadline = time.monotonic() + timeout
        while True:
            activity = get(endpoint)
            reports = [report for report in activity["reports"] if report["applied"]]
            if activity["state"] == "completed" or time.monotonic() >= deadline:
                break
            time.sleep(min(2, max(0, deadline - time.monotonic())))

    request_log = root / "requests.jsonl"
    requests = ([json.loads(line) for line in request_log.read_text().splitlines()]
                if request_log.exists() else [])
    finished = any(report["kind"] == "result" and marker + "_9" in report["text"]
                   for report in reports)
    evidence = {
        "activity_id": activity_id,
        "queued_at": queued_at,
        "state": activity["state"],
        "authenticated_inbox_reads": [
            entry["time"] for entry in requests
            if entry["time"] >= queued_at and entry["path"] == "/inbox"
            and entry["method"] == "GET" and entry["status"] == 200
        ],
        "inbox_auth_failures": [
            entry["time"] for entry in requests
            if entry["time"] >= queued_at and entry["path"] == "/inbox"
            and entry["status"] in (401, 403)
        ],
        "applied_report_kinds": [report["kind"] for report in reports],
        "expected_result": finished,
    }
    print(json.dumps(evidence), flush=True)
    return 0 if finished and evidence["authenticated_inbox_reads"] else 1


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--trial", type=Path, required=True)
    parser.add_argument("--timeout", type=int, default=300)
    args = parser.parse_args()
    if not 1 <= args.timeout <= 3300:
        parser.error("timeout must be 1..3300 seconds")
    raise SystemExit(run(args.trial, args.timeout))

