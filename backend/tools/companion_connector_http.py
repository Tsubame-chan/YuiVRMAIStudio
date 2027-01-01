"""Opt-in, single-binding REST facade for a private custom connector trial.

No model API, email sender, public listener, or separate job store. Muse's
actual connector authentication/approval behavior requires account acceptance.
"""
from __future__ import annotations

import os
import re
from typing import Annotated

from fastapi import FastAPI, HTTPException, Path, Query, Request
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse

from app.core.companion_activity import ActivityReport
from app.core.companion_grants import ExternalActivityService
from app.core.companion_v2 import CompanionStore, ID
from app.core.config import get_settings
from tools.companion_hook_signal import pending_hint


Identifier = Annotated[str, Path(pattern=ID)]


def create_app() -> FastAPI:
    settings = get_settings()
    if (os.environ.get("YUI_COMPANION_CONNECTOR_TESTING_ENABLED") != "true"
            or not settings.companion_v2_testing_enabled):
        raise RuntimeError("Connector requires both explicit testing flags")
    connection = os.environ.get("YUI_COMPANION_CONNECTOR_CONNECTION_ID", "")
    character = os.environ.get("YUI_COMPANION_CONNECTOR_CHARACTER_ID", "")
    if not re.fullmatch(ID, connection) or not re.fullmatch(ID, character):
        raise RuntimeError("Connector requires fixed connection and character IDs")
    companion = CompanionStore(settings.database_url)
    service = ExternalActivityService(companion)
    # Explicitly opt in to publishing this one-bit wake hint. The signal ID is a
    # public routing label, not an authentication secret; all data APIs stay gated.
    signal_id = os.environ.get("YUI_COMPANION_CONNECTOR_SIGNAL_ID", "")
    signal_grant = os.environ.get("YUI_COMPANION_CONNECTOR_SIGNAL_GRANT_ID", "")
    if signal_id or signal_grant:
        if not re.fullmatch(ID, signal_id) or not re.fullmatch(ID, signal_grant):
            raise RuntimeError("Hook signal requires fixed signal and grant IDs")
    signal_path = "/signals/" + signal_id if signal_id else None
    app = FastAPI(title="Yui private Companion connector", version="0.1.0",
                  docs_url=None, redoc_url=None)

    @app.middleware("http")
    async def authenticate(request: Request, call_next):
        # Protect schema as well as operations. Credentials never appear in URLs
        # or model-visible arguments. No cookie/owner-device-token fallback.
        if signal_path and request.method == "GET" and request.url.path == signal_path:
            response = await call_next(request)
            response.headers["Cache-Control"] = "no-store"
            return response
        value = request.headers.get("authorization", "")
        scheme, _, token = value.partition(" ")
        try:
            if scheme.lower() != "bearer" or not token.startswith("yui_cg_"):
                raise HTTPException(401, {"code": "invalid_companion_grant"})
            service.grants.authenticate_transport(token)
            request.state.grant_token = token
            response = await call_next(request)
        except HTTPException as exc:
            response = JSONResponse({"detail": exc.detail}, status_code=exc.status_code)
        response.headers["Cache-Control"] = "no-store"
        return response

    @app.exception_handler(RequestValidationError)
    async def invalid_request(request: Request, exc: RequestValidationError):
        # FastAPI's default errors echo input, including unexpected secret fields.
        return JSONResponse({"detail": {"code": "invalid_connector_request"}}, status_code=422)

    @app.get("/inbox", operation_id="yui_read_inbox",
             description="Read pending requests, answers and cancellation requests. No state change.")
    def inbox(request: Request, limit: Annotated[int, Query(ge=1, le=20)] = 20):
        return {"items": service.read_inbox(request.state.grant_token, connection, character, limit)}

    if signal_path:
        @app.get(signal_path, include_in_schema=False)
        def signal():
            return pending_hint(companion, signal_grant, connection, character)

    @app.get("/activities/{activity_id}", operation_id="yui_read_activity",
             description="Read current revisions, reports and answers for one granted activity.")
    def activity(request: Request, activity_id: Identifier):
        return service.read_activity(request.state.grant_token, connection, character, activity_id)

    @app.post("/notifications/{notification_id}/ack", operation_id="yui_acknowledge",
              description="Write a delivery receipt. This neither claims execution nor completes work.")
    def acknowledge(request: Request, notification_id: Identifier):
        return service.acknowledge(request.state.grant_token, connection, character, notification_id)

    @app.post("/activities/{activity_id}/reports", operation_id="yui_post_update",
              description="Write progress, question, result or stop acknowledgement to Yui. "
                          "No email, purchase, external action or memory mutation. "
                          "Retry with the same op_id and identical body; check applied in the response.")
    def report(request: Request, activity_id: Identifier, body: ActivityReport):
        return service.post_update(request.state.grant_token, connection, character, activity_id, body)

    original_openapi = app.openapi

    def openapi():
        schema = original_openapi()
        schema.setdefault("components", {})["securitySchemes"] = {
            "CompanionGrant": {"type": "http", "scheme": "bearer"}}
        schema["security"] = [{"CompanionGrant": []}]
        return schema

    app.openapi = openapi
    return app


if __name__ == "__main__":
    import uvicorn
    uvicorn.run(create_app(), host="127.0.0.1", port=8791, access_log=False)
