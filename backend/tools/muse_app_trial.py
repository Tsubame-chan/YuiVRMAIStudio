"""Bounded, disposable Muse + native Player acceptance harness.

Run from backend, with --directory pointing at a new absolute directory.
Only the 8791 connector may be exposed; the owner API stays on loopback 8005.
No email, inference API or personal DB. Secrets are written mode 0600, not logged.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import signal
import threading
import time
from uuid import uuid4


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--directory", type=Path, required=True)
    parser.add_argument("--duration", type=int, default=3600)
    parser.add_argument("--scheduled", action="store_true",
                        help="Use authenticated inbox checks only, without a public wake hint.")
    args = parser.parse_args()
    maximum_duration = 86400 if args.scheduled else 3600
    if (not args.directory.is_absolute() or args.directory.exists()
            or not 300 <= args.duration <= maximum_duration):
        parser.error(f"Use a fresh absolute directory and duration 300..{maximum_duration} seconds.")
    trial = args.directory
    trial.mkdir(mode=0o700)
    os.environ.update(DATABASE_URL="sqlite:///" + str(trial / "synthetic.db"),
        YUI_BACKEND_SETTINGS_PATH=str(trial / "settings.json"),
        COMPANION_V2_TESTING_ENABLED="true", YUI_COMPANION_CONNECTOR_TESTING_ENABLED="true",
        OPENAI_API_KEY="", XAI_API_KEY="", GEMINI_API_KEY="")

    from fastapi.testclient import TestClient
    from fastapi.responses import JSONResponse
    from app.main import app
    from app.core.config import get_settings
    from tools.companion_connector_http import create_app
    import uvicorn

    get_settings.cache_clear()

    def save(name, value):
        with os.fdopen(os.open(trial / name, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w") as f:
            json.dump(value, f, ensure_ascii=False, indent=2)

    with TestClient(app, base_url="http://localhost", client=("127.0.0.1", 4321)) as owner:
        assert owner.post("/admin/session", headers={"X-Yui-Admin": "1"}).status_code == 200
        owner.headers["X-Yui-Admin"] = "1"
        code = owner.post("/admin/api/sync/pairing").json()["code"]
        device = owner.post("/sync/pair", json={"name": "Muse isolated owner", "code": code}).json()
        owner.headers["Authorization"] = "Bearer " + device["token"]
        character = owner.post("/sync/characters", json={"name": "Synthetic Muse App Trial"}).json()["id"]
        connection, signal_id = uuid4().hex, uuid4().hex
        grant = owner.post("/companion/v2/grants", json={"connection_id": connection,
            "character_ids": [character], "operations": ["read_inbox", "acknowledge", "post_update"],
            "ttl_seconds": args.duration}).json()
        pairing = owner.post("/admin/api/sync/pairing").json()["code"]
        save("credentials.json", {"token": grant["token"]})
        save("pairing.json", {"code": pairing})
        save("connection.json", {"connection_id": connection, "character_id": character})
        descriptor = {"connection_id": connection, "character_id": character,
            "grant_id": grant["grant_id"], "expires_at": grant["expires_at"],
            "owner_url": "http://127.0.0.1:8005", "connector_port": 8791, "mode": "scheduled" if args.scheduled else "hook"}
        if not args.scheduled:
            descriptor.update(signal_id=signal_id, signal_path="/signals/" + signal_id)
        save("descriptor.json", descriptor)
        os.environ.update(YUI_COMPANION_CONNECTOR_CONNECTION_ID=connection,
            YUI_COMPANION_CONNECTOR_CHARACTER_ID=character,
            YUI_COMPANION_CONNECTOR_SIGNAL_ID="" if args.scheduled else signal_id,
            YUI_COMPANION_CONNECTOR_SIGNAL_GRANT_ID="" if args.scheduled else grant["grant_id"])
        connector = create_app()
        requests = []

        @connector.middleware("http")
        async def bounded_trial(request, call_next):
            now = time.monotonic()
            requests[:] = [t for t in requests if now - t < 60]
            if len(requests) >= 180:
                return JSONResponse({"error": "rate_limit"}, status_code=429)
            requests.append(now)
            if request.method == "POST":
                length = request.headers.get("content-length", "")
                if not length.isdigit() or int(length) > 65536:
                    return JSONResponse({"error": "body_limit"}, status_code=413)
            response = await call_next(request)
            with (trial / "requests.jsonl").open("a") as f:
                f.write(json.dumps({"time": time.time(), "method": request.method,
                    "path": request.url.path, "status": response.status_code}) + "\n")
            return response

        servers = [uvicorn.Server(uvicorn.Config(target, host="127.0.0.1", port=port,
                    access_log=False, log_level="error")) for target, port in ((app, 8005), (connector, 8791))]
        threads = [threading.Thread(target=s.run, daemon=True) for s in servers]
        stop = threading.Event()
        for sig in (signal.SIGTERM, signal.SIGINT):
            signal.signal(sig, lambda *_: stop.set())
        try:
            for thread in threads:
                thread.start()
            deadline = time.monotonic() + 15
            while not all(s.started for s in servers) and time.monotonic() < deadline:
                if not all(t.is_alive() for t in threads):
                    raise RuntimeError("Trial listener failed")
                stop.wait(0.05)
            if not all(s.started for s in servers):
                raise RuntimeError("Trial listener start timed out")
            print(json.dumps({"ready": True, "directory": str(trial), "owner_url": "http://127.0.0.1:8005",
                "expires_at": grant["expires_at"]}), flush=True)
            stop.wait(args.duration - 30)
        finally:
            owner.delete("/companion/v2/grants/" + grant["grant_id"])
            for server in servers:
                server.should_exit = True
            for thread in threads:
                thread.join(timeout=10)
            (trial / "credentials.json").unlink(missing_ok=True)
            (trial / "pairing.json").unlink(missing_ok=True)
            print("trial_stopped_grant_revoked", flush=True)


if __name__ == "__main__":
    main()
