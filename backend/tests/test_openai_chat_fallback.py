from app.core.config import Settings
from app.models.chat import ChatRequest, OpenAIChatOutput
from app.models.common import RequestContext
from app.providers.openai_chat import OpenAIChatProvider


def make_provider() -> OpenAIChatProvider:
    provider = OpenAIChatProvider.__new__(OpenAIChatProvider)
    provider.settings = Settings(openai_api_key="test-key")
    return provider


def test_parse_fallback_clean_json() -> None:
    parsed = make_provider()._parse_fallback(
        """
        {
          "text": "こんにちは。",
          "face": "Joy",
          "animation": "wave_small",
          "voice_style": "normal",
          "should_use_vision": false,
          "memory_action": "none",
          "should_tts": true
        }
        """
    )

    assert parsed is not None
    assert parsed.text == "こんにちは。"
    assert parsed.face == "Joy"
    assert parsed.animation == "wave_small"


def test_parse_fallback_json_code_fence() -> None:
    parsed = make_provider()._parse_fallback(
        """
        ```json
        {
          "text": "任せて。",
          "face": "Fun",
          "animation": "nod_small",
          "voice_style": "normal",
          "should_use_vision": false,
          "memory_action": "none",
          "should_tts": true
        }
        ```
        """
    )

    assert parsed is not None
    assert parsed.text == "任せて。"
    assert parsed.face == "Fun"
    assert parsed.animation == "nod_small"


def test_parse_fallback_bracket_tags() -> None:
    parsed = make_provider()._parse_fallback("[face: Joy] こんにちは [anim=nod_small]")

    assert parsed is not None
    assert parsed.text == "こんにちは"
    assert parsed.face == "Joy"
    assert parsed.animation == "nod_small"


def test_parse_fallback_garbage_stays_allowed() -> None:
    provider = make_provider()
    parsed = provider._parse_fallback("not json but still speech")

    assert parsed is not None
    assert parsed.text == "not json but still speech"
    assert parsed.face in provider.settings.available_faces
    assert parsed.animation in provider.settings.available_animations


def test_foreground_app_context_text() -> None:
    provider = make_provider()
    request = ChatRequest(
        request_id="test",
        message="今なにしてる？",
        context=RequestContext(
            extra={
                "foreground_app": {
                    "category": "Browser",
                    "display_name": "Chrome",
                    "process_name": "chrome",
                    "window_title": "ignored for privacy",
                }
            }
        ),
    )

    context = provider._foreground_app_context_text(request)

    assert context == "category=Browser, app=Chrome, process=chrome"


def test_instructions_require_concrete_search_results_without_raw_urls() -> None:
    provider = make_provider()
    instructions = provider._instructions() + provider._search_instructions()

    assert "concrete results" in instructions
    assert "3 to 6 useful candidates" in instructions
    assert "Do not include raw URLs" in instructions


def test_work_mode_uses_long_output_budget_and_short_spoken_fallback() -> None:
    provider = make_provider()
    request = ChatRequest(request_id="test", message="詳しく整理して", mode="work")
    output = OpenAIChatOutput(
        text="結論です。\nここから詳しい手順が続きます。" * 20,
        spoken_text="",
        face="Neutral",
        animation="idle_normal",
        voice_style="normal",
        should_use_vision=False,
        memory_action="none",
        should_tts=True,
    )

    response = provider._normalize_response(output, request)

    assert provider._max_output_tokens(request) == provider.settings.openai_work_max_output_tokens
    assert response.text.startswith("結論です。")
    assert response.spoken_text == "結論です。"
    assert len(response.spoken_text) < len(response.text)


def test_talk_mode_keeps_low_latency_output_budget() -> None:
    provider = make_provider()
    request = ChatRequest(request_id="test", message="こんにちは")

    assert provider._max_output_tokens(request) == provider.settings.openai_max_output_tokens
    assert "This is Talk mode" in provider._instructions(request)
    assert "This is Work mode" in provider._instructions(
        ChatRequest(request_id="work", message="調べて", mode="work")
    )


def test_web_search_tools_disabled_by_default_when_message_is_general() -> None:
    provider = make_provider()
    request = ChatRequest(request_id="test", message="こんにちは")

    assert provider._web_search_tools(request) == []


def test_web_search_tools_enabled_for_weather_question() -> None:
    provider = make_provider()
    request = ChatRequest(request_id="test", message="今日の東京の天気は？")

    tools = provider._web_search_tools(request)

    assert tools == [
        {
            "type": "web_search",
            "search_context_size": "low",
            "user_location": {
                "type": "approximate",
                "country": "JP",
                "timezone": "Asia/Tokyo",
            },
        }
    ]


def test_web_search_tools_can_be_disabled_by_settings() -> None:
    provider = OpenAIChatProvider.__new__(OpenAIChatProvider)
    provider.settings = Settings(openai_api_key="test-key", openai_web_search_enabled=False)
    request = ChatRequest(request_id="test", message="今日のニュースを調べて")

    assert provider._web_search_tools(request) == []
