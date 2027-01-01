from typing import Literal

from pydantic import BaseModel, Field, field_validator

from app.core.animation_catalog import available_animations, available_faces
from app.models.common import RequestContext


class ChatRequest(BaseModel):
    request_id: str = Field(..., description="Idempotency key supplied by the client.")
    user_id: str = "local_user"
    message: str
    language_code: Literal["ja", "en"] = "ja"
    context: RequestContext = Field(default_factory=RequestContext)
    mode: Literal["standard", "talk", "work"] = "standard"
    secret: bool = False
    custom_instruction: str = ""
    response_instruction: str = ""
    character_name: str = ""
    character_id: str | None = Field(default=None, max_length=128, pattern=r"^[A-Za-z0-9_.:-]+$")
    shared_character_id: str | None = Field(default=None, pattern=r"^[a-f0-9]{32}$")
    session_id: str | None = Field(default=None, max_length=128, pattern=r"^[A-Za-z0-9_.:-]+$")
    task_id: str | None = Field(default=None, max_length=128, pattern=r"^[A-Za-z0-9_.:-]+$")


class ChatResponse(BaseModel):
    text: str
    spoken_text: str = ""
    face: str = "Neutral"
    animation: str = "idle_normal"
    voice_style: str = "normal"
    should_use_vision: bool = False
    memory_action: Literal["none", "save", "update"] = "none"
    should_tts: bool = True
    shared_canonical: bool = False


class OpenAIChatOutput(BaseModel):
    text: str
    spoken_text: str = ""
    face: str = Field(json_schema_extra={"enum": list(available_faces())})
    animation: str = Field(json_schema_extra={"enum": list(available_animations())})
    voice_style: Literal["normal", "excited", "sad"] = "normal"
    should_use_vision: bool = False
    memory_action: Literal["none", "save", "update"] = "none"
    should_tts: bool = True

    @field_validator("face", mode="before")
    @classmethod
    def validate_face(cls, value: object) -> str:
        key = value.strip().lower() if isinstance(value, str) else ""
        return next((name for name in available_faces() if name.lower() == key), "Neutral")

    @field_validator("animation", mode="before")
    @classmethod
    def validate_animation(cls, value: object) -> str:
        key = value.strip().lower() if isinstance(value, str) else ""
        # Keep the same short forms as Unity's local inference adapter.
        key = {"wave": "wave_small", "nod": "nod_small", "idle": "idle_normal"}.get(key, key)
        return key if key in available_animations() else "idle_normal"


class ConversationItem(BaseModel):
    role: str
    message: str
    language_code: Literal["ja", "en"] = "ja"
    created_at: str


class RecentConversationsResponse(BaseModel):
    items: list[ConversationItem]
