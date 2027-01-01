from uuid import uuid4
import socket
import threading
import time

import httpx
import pytest
import uvicorn
from fastapi.testclient import TestClient

from app.core.companion_v2 import CompanionStore
from app.core.config import get_settings
from tools.companion_connector_http import create_app
from test_companion_v2 import client
from test_companion_activity import setup_work


def test_real_loopback_http_roundtrip_and_restart(connector):
    """Exercise real TCP/HTTP, then restart the facade against the same DB."""
    api, owner, character, connection, activity, grant, path = connector
    payload = {"op_id": uuid4().hex, "request_revision": 1,
               "expected_revision": 1, "kind": "result", "text": "LOOPBACK_ROUNDTRIP_OK"}
    receipt = None
    for attempt in range(2):
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            listener.listen(32)
            server = uvicorn.Server(uvicorn.Config(create_app(), access_log=False, log_level="error"))
            thread = threading.Thread(target=server.run, kwargs={"sockets": [listener]}, daemon=True)
            thread.start()
            try:
                deadline = time.monotonic() + 5
                while not server.started and thread.is_alive() and time.monotonic() < deadline:
                    time.sleep(0.01)
                assert server.started, "loopback server did not start"
                with httpx.Client(base_url=f"http://127.0.0.1:{listener.getsockname()[1]}",
                                  trust_env=False, timeout=5) as remote:
                    assert remote.get("/inbox").status_code == 401
                    remote.headers["Authorization"] = "Bearer " + grant["token"]
                    items = remote.get("/inbox").json()["items"]
                    if attempt == 0:
                        assert items[0]["request"] == "SYNTHETIC_TASK"
                    else:
                        assert items == []
                    response = remote.post(f"/activities/{activity}/reports", json=payload)
                    assert response.status_code == 200, response.text
                    if receipt is None:
                        receipt = response.json()
                        assert receipt["applied"] and receipt["state"] == "completed"
                    else:
                        assert response.json() == receipt  # durable retry after restart
                    assert remote.get(f"/activities/{activity}").json()["state"] == "completed"
                assert owner.get(f"{path}/{activity}").json()["reports"][-1]["text"] == payload["text"]
            finally:
                server.should_exit = True
                thread.join(timeout=5)
                assert not thread.is_alive(), "loopback server did not shut down"


@pytest.fixture
def connector(client, monkeypatch):
    owner, character, _ = client
    connection, conversation = setup_work(owner, character)
    activity = uuid4().hex
    path = f"/companion/v2/characters/{character}/activities"
    assert owner.post(path, json={"op_id": uuid4().hex, "activity_id": activity,
        "conversation_id": conversation, "request": "SYNTHETIC_TASK"}).status_code == 200
    grant = owner.post("/companion/v2/grants", json={"connection_id": connection,
        "character_ids": [character], "operations": ["read_inbox", "acknowledge", "post_update"]}).json()
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_TESTING_ENABLED", "true")
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_CONNECTION_ID", connection)
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_CHARACTER_ID", character)
    with TestClient(create_app(), headers={"Authorization": "Bearer " + grant["token"]}) as external:
        yield external, owner, character, connection, activity, grant, path


def test_disabled_by_default_and_requires_fixed_binding(client, monkeypatch):
    monkeypatch.delenv("YUI_COMPANION_CONNECTOR_TESTING_ENABLED", raising=False)
    with pytest.raises(RuntimeError):
        create_app()
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_TESTING_ENABLED", "true")
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_CONNECTION_ID", "invalid")
    with pytest.raises(RuntimeError):
        create_app()


def test_roundtrip_question_answer_replay_and_recovery(connector):
    api, owner, character, connection, activity, grant, path = connector
    item = api.get("/inbox").json()["items"][0]
    assert item["request"] == "SYNTHETIC_TASK"
    assert api.post(f'/notifications/{item["notification_id"]}/ack').status_code == 200
    assert api.get("/inbox").json() == {"items": []}
    current = api.get(f"/activities/{activity}").json()
    assert current["state"] == "queued"  # delivery receipt is not execution
    question = {"op_id": uuid4().hex, "request_revision": 1, "expected_revision": 1,
                "kind": "question", "text": "Which option?"}
    response = api.post(f"/activities/{activity}/reports", json=question)
    assert response.status_code == 200 and response.json()["applied"]
    assert api.post(f"/activities/{activity}/reports", json=question).json() == response.json()
    answer = owner.post(f"{path}/{activity}/commands", json={"op_id": uuid4().hex,
        "expected_revision": response.json()["revision"], "request_revision": 1,
        "command": "answer_question", "question_op_id": question["op_id"], "text": "Option A"})
    assert answer.status_code == 200, answer.text
    inbox = api.get("/inbox").json()["items"]
    assert inbox[0]["answer"]["text"] == "Option A"
    current = api.get(f"/activities/{activity}").json()
    result = {"op_id": uuid4().hex, "request_revision": current["request_revision"],
              "expected_revision": current["revision"], "kind": "result", "text": "Synthetic done"}
    receipt = api.post(f"/activities/{activity}/reports", json=result)
    assert receipt.json()["applied"] and receipt.json()["state"] == "completed"
    assert owner.get(f"{path}/{activity}").json()["reports"][-1]["text"] == "Synthetic done"


def test_auth_revocation_scope_and_schema(connector):
    api, owner, character, connection, activity, grant, path = connector
    schema = api.get("/openapi.json").json()
    assert len(schema["paths"]) == 4
    assert schema["security"] == [{"CompanionGrant": []}]
    assert grant["token"] not in str(schema)
    for endpoint in ("/openapi.json", "/inbox", f"/activities/{activity}"):
        assert api.get(endpoint, headers={"Authorization": ""}).status_code == 401
    readonly = owner.post("/companion/v2/grants", json={"connection_id": connection,
        "character_ids": [character], "operations": ["read_inbox"]}).json()
    assert api.post(f"/notifications/{uuid4().hex}/ack", headers={
        "Authorization": "Bearer " + readonly["token"]}).status_code == 403
    other_connection, other_conversation = setup_work(owner, character)
    other_id = uuid4().hex
    owner.post(path, json={"op_id": uuid4().hex, "activity_id": other_id,
        "conversation_id": other_conversation, "request": "OTHER_SECRET"})
    assert api.get(f"/activities/{other_id}").status_code == 404
    assert "OTHER_SECRET" not in api.get("/inbox").text
    owner.delete("/companion/v2/grants/" + grant["grant_id"])
    assert api.get("/inbox").status_code == 401


def test_validation_expiry_and_cancel_are_not_completion(connector):
    api, owner, character, connection, activity, grant, path = connector
    bad = api.post(f"/activities/{activity}/reports", json={"token": "DO_NOT_ECHO"})
    assert bad.status_code == 422 and "DO_NOT_ECHO" not in bad.text
    assert api.get("/inbox?limit=21").status_code == 422
    assert api.get("/activities/not-an-id").status_code == 422
    assert api.get("/inbox").headers["cache-control"] == "no-store"
    cancel = owner.post(f"{path}/{activity}/commands", json={"op_id": uuid4().hex,
        "expected_revision": 1, "request_revision": 1, "command": "cancel"})
    assert cancel.status_code == 200, cancel.text
    late = api.post(f"/activities/{activity}/reports", json={"op_id": uuid4().hex,
        "expected_revision": 1, "request_revision": 1, "kind": "result", "text": "late"})
    assert late.status_code == 200 and late.json()["applied"] is False
    assert api.get(f"/activities/{activity}").json()["state"] == "cancel_requested"
    with CompanionStore(get_settings().database_url).connect() as db:
        db.execute("UPDATE companion_v2_grants SET expires_at=0 WHERE id=?", (grant["grant_id"],))
    assert api.get("/openapi.json").status_code == 401


def test_public_hint_is_opt_in_scoped_and_never_exposes_task(connector, monkeypatch):
    api, owner, character, connection, activity, grant, path = connector
    signal = uuid4().hex
    signal_path = "/signals/" + signal
    assert api.get(signal_path, headers={"Authorization": ""}).status_code == 401
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_SIGNAL_ID", signal)
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_SIGNAL_GRANT_ID", grant["grant_id"])
    with TestClient(create_app()) as public:
        first = public.get(signal_path)
        assert first.status_code == 200
        hint = first.json()
        assert hint["pending"] is True and len(hint["version"]) == 64
        assert first.headers["cache-control"] == "no-store"
        assert all(value not in first.text for value in (
            character, connection, activity, grant["token"], grant["grant_id"], "SYNTHETIC_TASK"))
        assert public.get(signal_path).json() == hint
        # The public hint grants no access to schema, tasks, reports or other paths.
        for endpoint in ("/inbox", "/openapi.json", f"/activities/{activity}", "/signals/" + uuid4().hex):
            assert public.get(endpoint).status_code == 401
        assert public.post(signal_path).status_code == 401
        assert len(api.get("/openapi.json").json()["paths"]) == 4
        old = api.get("/inbox").json()["items"][0]
        api.post(f'/notifications/{old["notification_id"]}/ack')
        assert public.get(signal_path).json() == {"pending": False, "version": None}
        # Foreign connections must not wake this agent.
        _, foreign_conversation = setup_work(owner, character)
        owner.post(path, json={"op_id": uuid4().hex, "activity_id": uuid4().hex,
            "conversation_id": foreign_conversation, "request": "FOREIGN_PRIVATE_TASK"})
        assert public.get(signal_path).json()["pending"] is False
        # New request after ack must change version even if the hook missed idle.
        conversation = api.get(f"/activities/{activity}").json()["conversation_id"]
        owner.post(path, json={"op_id": uuid4().hex, "activity_id": uuid4().hex,
            "conversation_id": conversation, "request": "SECOND_PRIVATE_TASK"})
        second = public.get(signal_path).json()
        assert second["pending"] and second["version"] != hint["version"]
        owner.delete("/companion/v2/grants/" + grant["grant_id"])
        assert public.get(signal_path).json() == {"pending": False, "version": None}


def test_hint_fails_closed_for_expired_or_wrong_grant(connector, monkeypatch):
    _, owner, character, connection, activity, grant, path = connector
    signal = uuid4().hex
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_SIGNAL_ID", signal)
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_SIGNAL_GRANT_ID", uuid4().hex)
    with TestClient(create_app()) as public:
        assert public.get("/signals/" + signal).json() == {"pending": False, "version": None}
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_SIGNAL_GRANT_ID", grant["grant_id"])
    with CompanionStore(get_settings().database_url).connect() as db:
        db.execute("UPDATE companion_v2_grants SET expires_at=0 WHERE id=?", (grant["grant_id"],))
    with TestClient(create_app()) as public:
        assert public.get("/signals/" + signal).json() == {"pending": False, "version": None}


def test_replacement_grant_resumes_pending_work_on_same_signal(connector, monkeypatch):
    """Keep the job, connection and hook URL across expiry and a facade restart."""
    _, owner, character, connection, activity, grant, path = connector
    signal = uuid4().hex
    signal_path = "/signals/" + signal
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_SIGNAL_ID", signal)
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_SIGNAL_GRANT_ID", grant["grant_id"])
    old_header = {"Authorization": "Bearer " + grant["token"]}
    with TestClient(create_app()) as before:
        wake = before.get(signal_path).json()
        original = before.get("/inbox", headers=old_header).json()["items"][0]
        assert wake["pending"]
        # Simulate a disconnect before a durable report. Reading alone leaves the item pending.
        with CompanionStore(get_settings().database_url).connect() as db:
            db.execute("UPDATE companion_v2_grants SET expires_at=0 WHERE id=?", (grant["grant_id"],))
        assert before.get(signal_path).json() == {"pending": False, "version": None}
        assert before.get("/inbox", headers=old_header).status_code == 401

    replacement = owner.post("/companion/v2/grants", json={
        "connection_id": connection, "character_ids": [character],
        "operations": ["read_inbox", "acknowledge", "post_update"], "ttl_seconds": 3600,
    })
    assert replacement.status_code == 200
    fresh = replacement.json()
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_SIGNAL_GRANT_ID", fresh["grant_id"])
    with TestClient(create_app()) as after:
        assert after.get(signal_path).json() == wake
        assert after.get("/inbox", headers=old_header).status_code == 401
        after.headers["Authorization"] = "Bearer " + fresh["token"]
        assert after.get("/inbox").json()["items"] == [original]
        report = {"op_id": uuid4().hex, "request_revision": 1, "expected_revision": 1,
                  "kind": "result", "text": "Recovered once"}
        receipt = after.post(f"/activities/{activity}/reports", json=report).json()
        assert receipt["applied"] and receipt["state"] == "completed"
        assert after.post(f"/activities/{activity}/reports", json=report).json() == receipt
        assert after.get(signal_path).json() == {"pending": False, "version": None}
        assert owner.get(f"{path}/{activity}").json()["reports"][0]["text"] == report["text"]


def test_still_valid_saved_grant_can_resume_after_connector_restart(connector, monkeypatch):
    _, owner, character, connection, activity, grant, path = connector
    signal_path = "/signals/" + uuid4().hex
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_SIGNAL_ID", signal_path.rsplit("/", 1)[1])
    monkeypatch.setenv("YUI_COMPANION_CONNECTOR_SIGNAL_GRANT_ID", grant["grant_id"])
    auth = {"Authorization": "Bearer " + grant["token"]}

    with TestClient(create_app()) as before:
        hint = before.get(signal_path).json()
        item = before.get("/inbox", headers=auth).json()["items"][0]
        initial = before.get(f"/activities/{activity}", headers=auth).json()
        assert hint["pending"] and initial["state"] == "queued"

    # Restart with the same configuration and DB. The caller has not rotated
    # its saved secret, acknowledged delivery, or retained scratch files.
    with TestClient(create_app()) as after:
        assert after.get(signal_path).json() == hint
        assert after.get("/inbox", headers=auth).json()["items"] == [item]
        question = {
            "op_id": uuid4().hex, "request_revision": initial["request_revision"],
            "expected_revision": initial["revision"], "kind": "question", "text": "Which sample?",
        }
        posted = after.post(f"/activities/{activity}/reports", headers=auth, json=question)
        assert posted.status_code == 200 and posted.json()["state"] == "waiting_user"
        assert not after.get(signal_path).json()["pending"]

    answer = owner.post(f"{path}/{activity}/commands", json={
        "op_id": uuid4().hex, "expected_revision": posted.json()["revision"],
        "request_revision": initial["request_revision"], "command": "answer_question",
        "question_op_id": question["op_id"], "text": "Sample A",
    })
    assert answer.status_code == 200
    with TestClient(create_app()) as again:
        assert again.get(signal_path).json()["pending"]
        resumed = again.get("/inbox", headers=auth).json()["items"]
        assert len(resumed) == 1
        assert resumed[0]["activity_id"] == activity and resumed[0]["answer"]["text"] == "Sample A"
        cancel = owner.post(f"{path}/{activity}/commands", json={
            "op_id": uuid4().hex, "expected_revision": answer.json()["revision"],
            "request_revision": initial["request_revision"], "command": "cancel",
        })
        assert cancel.status_code == 200 and cancel.json()["state"] == "cancel_requested"
    with TestClient(create_app()) as final:
        assert final.get(signal_path).json()["pending"]
        notification = final.get("/inbox", headers=auth).json()["items"]
        assert len(notification) == 1 and notification[0]["kind"] == "cancel"
        stop = final.post(f"/activities/{activity}/reports", headers=auth, json={
            "op_id": uuid4().hex, "expected_revision": cancel.json()["revision"],
            "request_revision": initial["request_revision"], "kind": "cancel_ack", "text": "Stopped",
        })
        assert stop.status_code == 200 and stop.json()["state"] == "cancelled"
        assert not final.get(signal_path).json()["pending"]
