"""Exercise the actual provider request/response paths without external calls."""
import json
from types import SimpleNamespace

import httpx
import pytest

from app.core.animation_catalog import available_animations, available_faces
from app.core.config import Settings
from app.models.chat import ChatRequest, OpenAIChatOutput
from app.providers.lmstudio_chat import LMStudioChatProvider
from app.providers.openai_chat import OpenAIChatProvider
from app.providers.xai_chat import XAIChatProvider


def provider() -> OpenAIChatProvider:
    result = OpenAIChatProvider.__new__(OpenAIChatProvider)
    result.settings = Settings(_env_file=None)
    return result


def test_openai_requests_catalog_values_and_keeps_cues_out_of_speech():
    chat = provider()

    def create(**payload):
        fmt = payload["text"]["format"]
        assert fmt["strict"] and fmt["type"] == "json_schema"
        schema = fmt["schema"]["properties"]
        assert not fmt["schema"]["additionalProperties"]
        assert set(fmt["schema"]["required"]) == set(schema)
        assert schema["face"]["enum"] == list(available_faces())
        assert schema["animation"]["enum"] == list(available_animations())
        assert "wave_small" in payload["instructions"]
        result = OpenAIChatOutput(
            text="おはよう！", spoken_text="[face: Joy] おはよう！", face="Joy", animation="wave_small"
        )
        part = SimpleNamespace(type="output_text", text=result.model_dump_json())
        return SimpleNamespace(output=[SimpleNamespace(type="message", content=[part])])

    chat.client = SimpleNamespace(responses=SimpleNamespace(create=create))
    request = ChatRequest(request_id="hello", message="おはよう")
    reply = chat._normalize_response(chat._generate_structured(request, []), request)
    assert reply.text == reply.spoken_text == "おはよう！"
    assert (reply.face, reply.animation) == ("Joy", "wave_small")


@pytest.mark.anyio
@pytest.mark.parametrize("name", ["xai", "lmstudio", "litert_lm"])
@pytest.mark.parametrize("raw, expected", [
    ('{"text":"了解！","face":" joy ","animation":"NOD"}', ("了解！", "Joy", "nod_small")),
    ("[FACE=fun, animation: wave_big] こんにちは！", ("こんにちは！", "Fun", "wave_big")),
    ("[face: unknown] OK [anim=unsupported]", ("OK", "Neutral", "idle_normal")),
    ("Hello.", ("Hello.", "Neutral", "idle_normal")),
    ('{"text":"OK","animation":null}', ("OK", "Neutral", "idle_normal")),
])
async def test_compatible_chat_uses_same_cue_contract(name, raw, expected):
    def handle(request):
        instruction = json.loads(request.content)["messages"][0]["content"]
        assert "JSON" in instruction and "face" in instruction and "animation" in instruction
        assert "wave_small" in instruction and "nod_small" in instruction
        return httpx.Response(200, json={"choices": [{"message": {"content": raw}}]})

    settings = Settings(_env_file=None, chat_provider=name, xai_api_key="fake")
    kind = XAIChatProvider if name == "xai" else LMStudioChatProvider
    chat = kind(settings, transport=httpx.MockTransport(handle))
    try:
        reply = await chat.generate(ChatRequest(request_id="sample", message="hi"))
        assert (reply.text, reply.face, reply.animation) == expected
        assert reply.spoken_text == reply.text
    finally:
        await chat._client.aclose()


def test_work_keeps_code_and_spacing_and_does_not_perform_literal_cues():
    chat = provider()
    request = ChatRequest(request_id="code", mode="work", message="サンプルをください")
    code = '例です。\n```python\nif enabled:\n    print("[anim=wave_big]")\n```'
    output = chat._parse_fallback(code)
    reply = chat._normalize_response(output, request)
    assert reply.text == code
    assert reply.spoken_text == "例です。"
    assert (reply.face, reply.animation) == ("Neutral", "idle_normal")


def test_structured_work_preserves_literal_brackets_and_indentation():
    chat = provider()
    code = '[face: Joy]\n    [anim=nod_small]'
    output = OpenAIChatOutput(text=code, spoken_text="例です。", face="Neutral", animation="thinking")
    reply = chat._normalize_response(output, ChatRequest(request_id="work", mode="work", message="例"))
    assert reply.text == code
    assert reply.spoken_text == "例です。"
    assert reply.animation == "thinking"


@pytest.mark.parametrize("example", [
    '```json\n{\n    "text": "sample"\n}\n```',
    '例です。\n```json\n{"text":"Hello","face":"Joy","animation":"wave_big"}\n```',
    '[face: Joy](https://example.org) の解説です。',
])
def test_work_example_is_content_not_a_response_envelope(example):
    chat = provider()
    request = ChatRequest(request_id="example", mode="work", message="例")
    reply = chat._normalize_response(chat._parse_fallback(example), request)
    assert reply.text == example
    assert (reply.face, reply.animation) == ("Neutral", "idle_normal")


def test_compatibility_aliases_obey_enabled_catalog():
    chat = provider()
    chat.settings = Settings(_env_file=None, available_animations=("idle_normal",))
    output = chat._parse_fallback("[anim=wave] Hi")
    assert chat._normalize_response(output).animation == "idle_normal"
