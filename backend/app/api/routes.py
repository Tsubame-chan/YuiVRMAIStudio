import asyncio
from pathlib import Path
from datetime import date
import logging
from weakref import WeakValueDictionary

from fastapi import APIRouter, Depends, File, Form, HTTPException, Request, UploadFile, WebSocket, WebSocketDisconnect, status
from fastapi.responses import FileResponse

from app.core.config import Settings, get_settings
from app.core.device_sync import SyncStore
from app.core.companion_backend_writer import CompanionBackendWriter
from app.core.shared_conversation import SharedChat, shared_chat
from app.core.capabilities import provider_options
from app.core.runtime_events import record, diagnose, classify_error
from app.core.provider_status import build_provider_status, probe_http_tts, probe_voicevox
from app.core.tts_voices import default_voices_for_config, voice_options_for_config
from app.db.repositories import ChatRepository, ChatTurnConflict, MemoryRepository, UsageRepository
from app.db.sqlite import check_database
from app.models.chat import ChatRequest, ChatResponse, RecentConversationsResponse
from app.models.config import ConfigResponse
from app.models.external_info import WeatherCurrentResponse
from app.models.health import HealthResponse
from app.models.memory import (
    MAX_MEMORY_CHARS,
    MemoryItem,
    MemorySaveRequest,
    MemoryScope,
    MemorySearchRequest,
    MemorySearchResponse,
)
from app.models.realtime import (
    RealtimeAudioResponse,
    RealtimeProbeRequest,
    RealtimeProbeResponse,
    RealtimeStatusResponse,
)
from app.models.provider_status import ProviderStatusResponse
from app.models.stt import STTResponse
from app.models.tts import TTSRequest, TTSResponse
from app.models.usage import UsageLimits, UsageResponse
from app.models.vision import VisionResponse
from app.providers.openai_chat import ChatProviderError, OpenAIResponseError, ProviderConfigurationError
from app.providers.openai_realtime import RealtimeProvider, RealtimeProviderError
from app.providers.openai_stt import STTProviderError
from app.providers.openai_vision import VisionProviderError as OpenAIVisionProviderError
from app.providers.router import ProviderNotImplementedError, ProviderRouter
from app.providers.gemini_vision import VisionProviderError as GeminiVisionProviderError
from app.providers.voicevox_tts import TTSProviderError
from app.providers.weather import WeatherProvider, WeatherProviderError

router = APIRouter()
logger = logging.getLogger(__name__)


def get_chat_repository(settings: Settings = Depends(get_settings)) -> ChatRepository:
    return ChatRepository(settings.database_url)


def get_memory_repository(settings: Settings = Depends(get_settings)) -> MemoryRepository:
    return MemoryRepository(settings.database_url)


def get_usage_repository(settings: Settings = Depends(get_settings)) -> UsageRepository:
    return UsageRepository(settings.database_url)


def get_weather_provider(settings: Settings = Depends(get_settings)) -> WeatherProvider:
    return WeatherProvider(settings)


@router.get("/health", response_model=HealthResponse)
def health(settings: Settings = Depends(get_settings)) -> HealthResponse:
    database_ok = check_database(settings.database_url)
    return HealthResponse(
        status="ok" if database_ok else "degraded",
        version=settings.app_version,
        database="ok" if database_ok else "error",
        providers={
            "openai_configured": bool(settings.openai_api_key),
            "gemini_configured": bool(settings.gemini_api_key),
            "xai_configured": bool(settings.xai_api_key),
            "chat_provider": settings.chat_provider,
            "vision_provider": settings.vision_provider,
            "tts_provider": settings.tts_provider,
            "stt_provider": settings.stt_provider,
            "voicevox_base_url": settings.voicevox_base_url,
            "http_tts_configured": bool(settings.http_tts_base_url),
            "http_tts_provider_id": settings.http_tts_provider_id,
            "lmstudio_base_url": settings.lmstudio_base_url,
        },
        features={
            "stable_chat": True,
            "voice_input": bool(settings.openai_api_key),
            "vision": bool(settings.openai_api_key or settings.gemini_api_key),
            "local_voicevox_tts": settings.tts_provider == "voicevox",
            "local_aivis_tts": settings.tts_provider == "aivis",
            "external_http_tts": settings.tts_provider == "http" and bool(settings.http_tts_base_url),
            "realtime": bool(settings.openai_api_key),
            "realtime_voicevox": bool(settings.openai_api_key),
            "app_awareness_context": False,
        },
    )


@router.get("/config", response_model=ConfigResponse)
def config(settings: Settings = Depends(get_settings)) -> ConfigResponse:
    chat_providers = [p for p in provider_options("chat") if p != "xai"]
    if settings.xai_api_key:
        chat_providers.append("xai")
    vision_providers = ["openai"]
    stt_providers = ["openai"]
    tts_providers = ["voicevox"]
    if settings.aivis_base_url:
        tts_providers.append("aivis")
    if settings.http_tts_base_url:
        tts_providers.append("http")
    return ConfigResponse(
        character_name=settings.character_name,
        chat_provider=settings.chat_provider,
        chat_providers=chat_providers,
        vision_provider=settings.vision_provider,
        vision_providers=vision_providers,
        tts_provider=settings.tts_provider,
        tts_providers=tts_providers,
        tts_recommendation={
            "default": "voicevox",
            "mobile_default": "voicevox_core",
            "desktop_quality": "aivis",
            "macos_apple_silicon": "irodori_mlx",
            "windows_nvidia": "irodori_server",
            "windows_cpu": "voicevox",
            "aivis_label": "AivisSpeech HD",
            "irodori_mlx_label": "Irodori MLX VoiceDesign",
            "irodori_server_label": "Irodori-TTS-Server for Windows NVIDIA",
        },
        tts_voice_options=voice_options_for_config(tts_providers),
        tts_default_voice=default_voices_for_config(tts_providers),
        stt_provider=settings.stt_provider,
        stt_providers=stt_providers,
        default_user_id=settings.default_user_id,
        limits={
            "daily_chat": settings.daily_chat_limit,
            "daily_vision": settings.daily_vision_limit,
            "daily_stt_minutes": settings.daily_stt_minutes_limit,
            "daily_tts": settings.daily_tts_limit,
        },
    )


@router.get("/providers/status", response_model=ProviderStatusResponse)
async def providers_status(settings: Settings = Depends(get_settings)) -> ProviderStatusResponse:
    database_ok = check_database(settings.database_url)
    voicevox_status, http_tts_status, aivis_status = await asyncio.gather(
        probe_voicevox(settings), probe_http_tts(settings),
        probe_voicevox(settings.model_copy(update={"voicevox_base_url": settings.aivis_base_url})),
    )
    return build_provider_status(
        settings,
        database_ok=database_ok,
        voicevox_status=voicevox_status,
        http_tts_status=http_tts_status,
        aivis_status=aivis_status,
    )


@router.get("/realtime/status", response_model=RealtimeStatusResponse)
def realtime_status(settings: Settings = Depends(get_settings)) -> RealtimeStatusResponse:
    return RealtimeProvider(settings).status()


def _normalize_realtime_audio_mode(mode: str) -> str:
    normalized = (mode or "voice").strip().lower()
    if normalized == "translate":
        return "translate"
    if normalized in {"voice_text", "voicevox", "aivis"}:
        return "voice_text"
    return "voice"


@router.post("/realtime/probe", response_model=RealtimeProbeResponse)
async def realtime_probe(
    request: RealtimeProbeRequest,
    settings: Settings = Depends(get_settings),
) -> RealtimeProbeResponse:
    return await RealtimeProvider(settings).probe(request.mode, request.connect)


@router.post("/realtime/audio", response_model=RealtimeAudioResponse)
async def realtime_audio(
    audio: UploadFile = File(...),
    mode: str = Form("voice"),
    instructions: str = Form(""),
    user_id: str = Form(""),
    character_id: str = Form(""),
    secret: bool = Form(False),
    settings: Settings = Depends(get_settings),
    repository: ChatRepository = Depends(get_chat_repository),
    memory_repository: MemoryRepository = Depends(get_memory_repository),
) -> RealtimeAudioResponse:
    provider = RealtimeProvider(settings, repository, memory_repository)
    record("generating", operation="realtime", provider="openai", model=settings.openai_realtime_model)
    try:
        return await provider.respond_to_wav(
            await audio.read(),
            _normalize_realtime_audio_mode(mode),  # type: ignore[arg-type]
            instructions=instructions, user_id=user_id, character_id=character_id or None, secret=secret,
        )
    except RealtimeProviderError as exc:
        diagnose(exc, operation="realtime", provider="openai")
        raise HTTPException(
            status_code=status.HTTP_502_BAD_GATEWAY,
            detail=str(exc),
        ) from exc


@router.websocket("/realtime/stream")
async def realtime_stream(
    websocket: WebSocket,
    settings: Settings = Depends(get_settings),
    repository: ChatRepository = Depends(get_chat_repository),
    memory_repository: MemoryRepository = Depends(get_memory_repository),
) -> None:
    origin = websocket.headers.get("origin")
    expected = ("https" if websocket.url.scheme == "wss" else "http") + "://" + websocket.headers.get("host", "")
    if origin and origin != expected:
        await websocket.close(code=1008)
        return
    await websocket.accept()
    try:
        await RealtimeProvider(settings, repository, memory_repository).relay_unity_stream(websocket)
    except WebSocketDisconnect:
        return
    except Exception as exc:
        logger.exception("Realtime stream failed")
        try:
            await websocket.send_json({"type": "error", "message": str(exc)})
        except Exception:
            return


# Serialize retries in this worker. Never share response objects across callers:
# each waiter must pass the repository's user, session and message checks.
_chat_locks: WeakValueDictionary = WeakValueDictionary()


@router.post("/chat", response_model=ChatResponse)
async def chat(
    request: ChatRequest,
    settings: Settings = Depends(get_settings),
    repository: ChatRepository = Depends(get_chat_repository),
    memory_repository: MemoryRepository = Depends(get_memory_repository),
    http_request: Request = None,
) -> ChatResponse:
    if request.shared_character_id:
        scheme, _, token = (http_request.headers.get("authorization", "") if http_request else "").partition(" ")
        if scheme.lower() != "bearer" or not token or len(token) > 256:
            raise HTTPException(401, "端末をPCの管理画面で登録してください。")
        sync = SyncStore(settings.database_url)
        sync.authenticate(token)
        with sync.connect() as db:
            mode = sync.character_mode(db, request.shared_character_id)
        if mode == "active_v2":
            if not request.session_id:
                raise HTTPException(422, {"code": "shared_session_required"})
            body = SharedChat(request_id=request.request_id, session_id=request.session_id,
                              message=request.message, secret=request.secret,
                              mode="work" if request.mode == "work" else "talk",
                              response_instruction=request.response_instruction, language_code=request.language_code,
                              context=request.context)
            result = await shared_chat(CompanionBackendWriter(settings.database_url, require_active=True),
                                       settings, request.shared_character_id, body)
            return result.model_copy(update={"shared_canonical": True})
    elif request.character_id:
        sync = SyncStore(settings.database_url)
        with sync.connect() as db:
            if sync.character_mode(db, request.character_id) == "active_v2":
                raise HTTPException(409, {"code": "shared_character_binding_required"})

    if request.secret:
        return await _ordinary_chat(request, settings, repository, memory_repository)
    key = (asyncio.get_running_loop(), settings.database_url, request.request_id)
    lock = _chat_locks.setdefault(key, asyncio.Lock())
    async with lock:
        return await _ordinary_chat(request, settings, repository, memory_repository)


async def _ordinary_chat(
    request: ChatRequest, settings: Settings, repository: ChatRepository, memory_repository: MemoryRepository,
) -> ChatResponse:
    try:
        cached = None if request.secret else repository.get_cached_response(
            request.request_id, request.user_id, request.character_id, request.session_id, request.task_id,
            request.message,
        )
    except ChatTurnConflict as exc:
        raise HTTPException(409, {"code": "chat_request_id_conflict"}) from exc
    if cached is not None:
        record("cached", operation="chat")
        return cached

    provider_router = ProviderRouter(settings)
    try:
        provider = provider_router.chat()
        history = repository.list_recent_messages(request.user_id, character_id=request.character_id, session_id=request.session_id)
        if request.context.extra is None:
            request.context.extra = {}
        request.context.extra["memories"] = [
            item.model_dump()
            for item in _memory_context(
                memory_repository=memory_repository,
                user_id=request.user_id,
                query=request.message,
                character_id=request.character_id,
            )
        ]
        record("context_ready", operation="chat", provider=provider.name, counts={
            "history": len(history), "memories": len(request.context.extra["memories"]),
            "local_memory_chars": len(str(request.context.extra.get("character_memory") or "")),
            "screen_chars": len(request.context.screen_context or ""),
        })
        record("generating", operation="chat", provider=provider.name, model=_chat_model_name(settings, provider.name))
        response = await provider.generate(request, history=history)
    except ProviderConfigurationError as exc:
        diagnose(exc, operation="chat", provider=settings.chat_provider)
        raise HTTPException(
            status_code=status.HTTP_503_SERVICE_UNAVAILABLE,
            detail=str(exc),
        ) from exc
    except ProviderNotImplementedError as exc:
        raise HTTPException(
            status_code=status.HTTP_501_NOT_IMPLEMENTED,
            detail=str(exc),
        ) from exc
    except ChatProviderError as exc:
        diagnose(exc, operation="chat", provider=settings.chat_provider)
        raise HTTPException(
            status_code=status.HTTP_502_BAD_GATEWAY,
            detail=exc.detail(request.language_code) if isinstance(exc, OpenAIResponseError)
            else "Chat provider request failed.",
        ) from exc

    if request.secret:
        return response
    try:
        saved = repository.save_chat_turn(
            request_id=request.request_id,
            user_id=request.user_id,
            user_message=request.message,
            response=response,
            provider=provider.name,
            model=_chat_model_name(settings, provider.name),
            character_id=request.character_id,
            session_id=request.session_id,
            task_id=request.task_id,
            usage_metadata={"mode": request.mode},
        )
    except ChatTurnConflict as exc:
        raise HTTPException(409, {"code": "chat_request_id_conflict"}) from exc
    if saved is not None:
        return saved
    # A large message is valid chat input. Do not fail a completed turn or
    # silently truncate a personal fact when it exceeds the memory limit.
    note = f"User said: {request.message}"
    if response.memory_action == "save" and len(note) <= MAX_MEMORY_CHARS:
        memory_repository.save(
            MemorySaveRequest(
                user_id=request.user_id,
                character_id=request.character_id,
                content=note,
                importance=3,
                tags=["auto", "chat"],
            )
        )
    return response


def _chat_model_name(settings: Settings, provider_name: str) -> str:
    if provider_name == "litert_lm":
        return settings.litert_lm_chat_model
    if provider_name == "lmstudio":
        return settings.lmstudio_chat_model
    if provider_name == "xai":
        return settings.xai_chat_model
    return settings.openai_chat_model


def _memory_context(
    *,
    memory_repository: MemoryRepository,
    user_id: str,
    query: str,
    character_id: str | None = None,
) -> list[MemoryItem]:
    memories = memory_repository.search(
        MemorySearchRequest(user_id=user_id, query=query, limit=5, character_id=character_id)
    )
    if memories:
        return memories
    return memory_repository.list_recent(user_id=user_id, limit=5, character_id=character_id)


@router.get("/conversations/recent", response_model=RecentConversationsResponse)
def recent_conversations(
    user_id: str = "local_user",
    limit: int = 20,
    offset: int = 0,
    character_id: str | None = None,
    session_id: str | None = None,
    repository: ChatRepository = Depends(get_chat_repository),
) -> RecentConversationsResponse:
    limit = max(1, min(limit, 100))
    return RecentConversationsResponse(
        items=repository.list_recent_conversations(user_id=user_id, limit=limit, character_id=character_id, session_id=session_id, offset=max(0, offset))
    )


@router.delete("/conversations")
def clear_conversations(
    user_id: str = "local_user",
    repository: ChatRepository = Depends(get_chat_repository),
    memory_repository: MemoryRepository = Depends(get_memory_repository),
) -> dict[str, int | str]:
    deleted = repository.clear_user_cache(user_id=user_id)
    deleted["memories"] = memory_repository.clear_user_memories(user_id=user_id)
    return {"status": "ok", **deleted}


@router.post("/tts", response_model=TTSResponse)
async def tts(
    request: TTSRequest,
    settings: Settings = Depends(get_settings),
    usage_repository: UsageRepository = Depends(get_usage_repository),
) -> TTSResponse:
    provider_router = ProviderRouter(settings)
    try:
        provider, response = await _synthesize_tts_with_fallback(provider_router, request, settings)
        usage_repository.log(
            request_id=request.request_id,
            user_id=settings.default_user_id,
            provider=provider.name,
            model=None,
            operation="tts",
            metadata={
                "format": response.format,
                **({"voice_profile_id": request.voice_profile_id} if request.voice_profile_id else {
                    "speaker_id": request.speaker_id, "speed_scale": request.speed_scale,
                }),
            },
        )
        return response
    except ProviderNotImplementedError as exc:
        raise HTTPException(
            status_code=status.HTTP_501_NOT_IMPLEMENTED,
            detail=str(exc),
        ) from exc
    except TTSProviderError as exc:
        if not request.voice_profile_id:
            diagnose(exc, operation="tts", provider=request.provider or settings.tts_provider)
        raise HTTPException(
            status_code=status.HTTP_502_BAD_GATEWAY,
            detail="TTS provider request failed.",
        ) from exc


_AUDIO_DIR = (Path(__file__).resolve().parents[2] / "data" / "audio").resolve()


@router.post("/tts/audio")
async def tts_audio(
    request: TTSRequest,
    settings: Settings = Depends(get_settings),
    usage_repository: UsageRepository = Depends(get_usage_repository),
) -> FileResponse:
    provider_router = ProviderRouter(settings)
    try:
        provider, response = await _synthesize_tts_with_fallback(provider_router, request, settings)
        usage_repository.log(
            request_id=request.request_id,
            user_id=settings.default_user_id,
            provider=provider.name,
            model=None,
            operation="tts",
            metadata={
                "format": response.format,
                **({"voice_profile_id": request.voice_profile_id} if request.voice_profile_id else {
                    "speaker_id": request.speaker_id, "speed_scale": request.speed_scale,
                }),
                "direct_audio": True,
            },
        )
        filename = response.audio_url.rsplit("/", 1)[-1]
        return _audio_file_response(filename)
    except ProviderNotImplementedError as exc:
        raise HTTPException(
            status_code=status.HTTP_501_NOT_IMPLEMENTED,
            detail=str(exc),
        ) from exc
    except TTSProviderError as exc:
        if not request.voice_profile_id:
            diagnose(exc, operation="tts", provider=request.provider or settings.tts_provider)
        raise HTTPException(
            status_code=status.HTTP_502_BAD_GATEWAY,
            detail="TTS provider request failed.",
        ) from exc


async def _synthesize_tts_with_fallback(
    provider_router: ProviderRouter,
    request: TTSRequest,
    settings: Settings,
):
    if request.voice_profile_id:
        from app.core.voice_library import resolve_profile
        try:
            resolved, profile_settings, profile, snapshot = resolve_profile(request.voice_profile_id, request, settings)
        except ValueError:
            raise HTTPException(422, "音声プリセットまたは対応する調整値を確認してください。") from None
        if request.provider and request.provider != resolved.provider:
            raise HTTPException(422, "音声プリセットと指定した提供元が一致しません。")
        selected = ProviderRouter(profile_settings).tts(resolved.provider)
        record("generating", operation="tts", provider=selected.name)
        try:
            return selected, await selected.synthesize(resolved)
        except TTSProviderError as exc:
            if not profile['fallback_profile_id']:
                diagnose(exc, operation="tts", provider=selected.name)
                raise
            alternate, alternate_settings, _, _ = resolve_profile(profile['fallback_profile_id'], request, settings, snapshot, apply_overrides=False)
            record("fallback", operation="tts", provider=alternate.provider, code=classify_error(exc))
            fallback = ProviderRouter(alternate_settings).tts(alternate.provider)
            try:
                return fallback, await fallback.synthesize(alternate)
            except TTSProviderError as error:
                diagnose(error, operation="tts", provider=fallback.name)
                raise
    provider = provider_router.tts(request.provider)
    record("generating", operation="tts", provider=provider.name)
    try:
        return provider, await provider.synthesize(request)
    except TTSProviderError as exc:
        fallback_provider_name = (settings.tts_fallback_provider or "").strip().lower()
        if (
            request.provider is not None
            or not fallback_provider_name
            or fallback_provider_name == (provider.name or "").strip().lower()
        ):
            raise
        record("fallback", operation="tts", provider=fallback_provider_name, code=classify_error(exc))
        fallback_provider = provider_router.tts(fallback_provider_name)
        return fallback_provider, await fallback_provider.synthesize(request)


@router.get("/audio/{filename}")
def audio(filename: str) -> FileResponse:
    return _audio_file_response(filename)


def _audio_file_response(filename: str) -> FileResponse:
    # Reject obvious traversal patterns and any path separator before touching the filesystem.
    if (
        not filename
        or "/" in filename
        or "\\" in filename
        or ".." in filename
        or "\x00" in filename
        or filename.startswith(".")
    ):
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Audio not found.")

    media_types = {
        ".wav": "audio/wav",
        ".mp3": "audio/mpeg",
        ".ogg": "audio/ogg",
    }
    suffix = Path(filename).suffix.lower()
    media_type = media_types.get(suffix)
    if media_type is None:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Audio not found.")

    candidate = (_AUDIO_DIR / filename).resolve()
    # `is_relative_to` ensures the resolved path is contained inside the audio dir.
    if not candidate.is_relative_to(_AUDIO_DIR) or not candidate.is_file():
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Audio not found.")

    return FileResponse(candidate, media_type=media_type, filename=filename)


@router.post("/stt", response_model=STTResponse)
async def stt(
    audio: UploadFile = File(...),
    duration_ms: int | None = Form(default=None),
    language_code: str = Form(default="ja", pattern="^(ja|en)$"),
    settings: Settings = Depends(get_settings),
    usage_repository: UsageRepository = Depends(get_usage_repository),
) -> STTResponse:
    if settings.stt_provider == "openai" and not settings.openai_api_key:
        record("issue", operation="stt", provider="openai", code="missing_key")
        raise HTTPException(status_code=503, detail="Backend OpenAI key is not configured. Configure OPENAI_API_KEY for this backend, or use OpenAI API mode with the app's key.")
    audio_bytes = await audio.read()
    if not audio_bytes:
        raise HTTPException(status_code=status.HTTP_400_BAD_REQUEST, detail="Audio file is empty.")
    if len(audio_bytes) > 25 * 1024 * 1024:
        raise HTTPException(
            status_code=status.HTTP_413_REQUEST_ENTITY_TOO_LARGE,
            detail="Audio file is larger than 25 MB.",
        )

    provider_router = ProviderRouter(settings)
    try:
        provider = provider_router.stt()
        record("generating", operation="stt", provider=provider.name, model=settings.openai_transcribe_model)
        response = await provider.transcribe(
            audio_bytes=audio_bytes,
            filename=audio.filename or "audio.wav",
            language_code=language_code,
        )
        usage_repository.log(
            request_id=None,
            user_id=settings.default_user_id,
            provider=provider.name,
            model=settings.openai_transcribe_model,
            operation="stt",
            metadata={
                "filename": audio.filename,
                "content_type": audio.content_type,
                "bytes": len(audio_bytes),
                "duration_ms": duration_ms,
            },
        )
        return response
    except ProviderNotImplementedError as exc:
        raise HTTPException(
            status_code=status.HTTP_501_NOT_IMPLEMENTED,
            detail=str(exc),
        ) from exc
    except STTProviderError as exc:
        diagnose(exc, operation="stt", provider=settings.stt_provider)
        logger.exception(
            "STT provider request failed. filename=%s content_type=%s bytes=%s duration_ms=%s",
            audio.filename,
            audio.content_type,
            len(audio_bytes),
            duration_ms,
        )
        raise HTTPException(
            status_code=status.HTTP_502_BAD_GATEWAY,
            detail=f"STT provider request failed: {_safe_error_detail(exc)}",
        ) from exc


@router.post("/vision", response_model=VisionResponse)
async def vision(
    image: UploadFile = File(...),
    prompt_type: str = Form(default="screen"),
    settings: Settings = Depends(get_settings),
    usage_repository: UsageRepository = Depends(get_usage_repository),
) -> VisionResponse:
    image_bytes = await image.read()
    if not image_bytes:
        raise HTTPException(status_code=status.HTTP_400_BAD_REQUEST, detail="Image file is empty.")
    if len(image_bytes) > 20 * 1024 * 1024:
        raise HTTPException(
            status_code=status.HTTP_413_REQUEST_ENTITY_TOO_LARGE,
            detail="Image file is larger than 20 MB.",
        )

    content_type = image.content_type or "image/jpeg"
    if content_type not in {"image/jpeg", "image/png", "image/webp", "image/heic", "image/heif"}:
        raise HTTPException(
            status_code=status.HTTP_415_UNSUPPORTED_MEDIA_TYPE,
            detail=f"Unsupported image content type: {content_type}",
        )

    provider_router = ProviderRouter(settings)
    try:
        provider = provider_router.vision()
        record("generating", operation="vision", provider=provider.name, model=settings.openai_vision_model if provider.name=="openai" else settings.gemini_vision_model)
        response = await provider.analyze_image(
            image_bytes=image_bytes,
            prompt_type=prompt_type,
            mime_type=content_type,
        )
        usage_repository.log(
            request_id=response.vision_result_id,
            user_id=settings.default_user_id,
            provider=provider.name,
            model=(
                settings.openai_vision_model
                if provider.name == "openai"
                else settings.gemini_vision_model
            ),
            operation="vision",
            metadata={
                "filename": image.filename,
                "content_type": content_type,
                "bytes": len(image_bytes),
                "prompt_type": prompt_type,
            },
        )
        return response
    except ProviderNotImplementedError as exc:
        raise HTTPException(
            status_code=status.HTTP_501_NOT_IMPLEMENTED,
            detail=str(exc),
        ) from exc
    except (GeminiVisionProviderError, OpenAIVisionProviderError) as exc:
        logger.exception(
            "Vision provider request failed. filename=%s content_type=%s bytes=%s prompt_type=%s",
            image.filename,
            content_type,
            len(image_bytes),
            prompt_type,
        )
        raise HTTPException(
            status_code=status.HTTP_502_BAD_GATEWAY,
            detail=f"Vision provider request failed: {_safe_error_detail(exc)}",
        ) from exc


def _safe_error_detail(exc: Exception, max_length: int = 300) -> str:
    detail = str(exc).strip() or exc.__class__.__name__
    detail = detail.replace("\r", " ").replace("\n", " ")
    return detail[:max_length]


@router.get("/external/weather/current", response_model=WeatherCurrentResponse)
async def external_current_weather(
    location: str,
    provider: WeatherProvider = Depends(get_weather_provider),
) -> WeatherCurrentResponse:
    try:
        return await provider.current_weather(location)
    except WeatherProviderError as exc:
        raise HTTPException(
            status_code=status.HTTP_502_BAD_GATEWAY,
            detail=_safe_error_detail(exc),
        ) from exc


@router.post("/memory/save", response_model=MemoryItem)
def memory_save(
    request: MemorySaveRequest,
    repository: MemoryRepository = Depends(get_memory_repository),
) -> MemoryItem:
    return repository.save(request)


@router.post("/memory/{memory_id}/update", response_model=MemoryItem)
def memory_update(memory_id: int, request: MemorySaveRequest,
                  repository: MemoryRepository = Depends(get_memory_repository)) -> MemoryItem:
    item = repository.update(memory_id, request)
    if item is None:
        raise HTTPException(status_code=404, detail="Memory not found")
    return item


@router.post("/memory/{memory_id}/delete")
def memory_delete(memory_id: int, request: MemoryScope,
                  repository: MemoryRepository = Depends(get_memory_repository)) -> dict[str, bool]:
    if not repository.delete(memory_id, request.user_id, request.character_id):
        raise HTTPException(status_code=404, detail="Memory not found")
    return {"deleted": True}


@router.post("/memory/search", response_model=MemorySearchResponse)
def memory_search(
    request: MemorySearchRequest,
    repository: MemoryRepository = Depends(get_memory_repository),
) -> MemorySearchResponse:
    return MemorySearchResponse(items=repository.search(request))


@router.get("/usage", response_model=UsageResponse)
def usage(
    user_id: str | None = None,
    settings: Settings = Depends(get_settings),
    repository: UsageRepository = Depends(get_usage_repository),
) -> UsageResponse:
    return repository.daily_usage(
        target_date=date.today(),
        user_id=user_id,
        limits=UsageLimits(
            chat_count=settings.daily_chat_limit,
            vision_count=settings.daily_vision_limit,
            stt_minutes=settings.daily_stt_minutes_limit,
            tts_count=settings.daily_tts_limit,
        ),
    )

@router.get('/tts/profiles')
def tts_profiles(settings: Settings = Depends(get_settings)):
    from app.core.voice_library import load, endpoints
    data, _ = load(settings)
    known = endpoints(data, settings)
    return {'items': [{'id':p['id'], 'name':p['name'], 'provider':known[p['endpoint_id']]['provider_type']}
                      for p in data['profiles'] if p['endpoint_id'] in known]}
