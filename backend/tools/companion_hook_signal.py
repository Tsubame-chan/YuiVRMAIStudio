"""Opt-in, intentionally public wake hint; never a task or credential API.

Muse hooks cannot use connector credentials. A hint can wake the agent, which
must then authenticate to the existing connector. This does not invoke Muse.
"""
from __future__ import annotations

import hashlib
import json
import time

from fastapi import HTTPException

from app.core.companion_v2 import CompanionStore


def pending_hint(store: CompanionStore, grant_id: str, connection: str, character: str) -> dict:
    with store.connect() as db:
        grant = db.execute("""SELECT g.owner_principal FROM companion_v2_grants g
            WHERE g.id=? AND g.connection_id=? AND g.revoked_at IS NULL AND g.expires_at>?
              AND EXISTS (SELECT 1 FROM companion_v2_grant_characters c
                          WHERE c.grant_id=g.id AND c.character_id=?)
              AND EXISTS (SELECT 1 FROM companion_v2_grant_operations o
                          WHERE o.grant_id=g.id AND o.operation='read_inbox')""",
            (grant_id, connection, time.time(), character)).fetchone()
        if grant is None:
            return {"pending": False, "version": None}
        try:
            store.authorize(db, grant["owner_principal"], character)
        except HTTPException:
            return {"pending": False, "version": None}
        rows = db.execute("""SELECT o.id FROM companion_v2_activity_outbox o
            JOIN companion_v2_activities a ON a.id=o.activity_id
            WHERE o.connection_id=? AND a.character_id=? AND o.state='pending'
              AND o.request_revision=a.request_revision
            ORDER BY o.id LIMIT 20""", (connection, character)).fetchall()
        # A boolean edge alone loses B if A is acked and B arrives between polls.
        # Fingerprint the notification set; expose neither IDs, count nor content.
        version = hashlib.sha256(json.dumps([r["id"] for r in rows]).encode()).hexdigest() if rows else None
        return {"pending": bool(rows), "version": version}
