import json
from types import SimpleNamespace as Item

import httpx
import pytest
from fastapi import HTTPException
from openai import OpenAI

from app.api import routes
from app.core.config import Settings
from app.models.chat import ChatRequest, OpenAIChatOutput
from app.providers.openai_chat import ChatProviderError, OpenAIChatProvider, OpenAIResponseError
from app.providers.openai_tools import append_response_citations, build_web_search_tools


def test_web_search_tools_auto_skips_general_chat() -> None:
    settings = Settings(openai_api_key="test-key")

    assert build_web_search_tools(settings, "こんにちは") == []


def test_web_search_tools_auto_enables_current_weather_lookup() -> None:
    settings = Settings(openai_api_key="test-key")

    assert build_web_search_tools(settings, "今日の東京の天気は？") == [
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


def test_web_search_tools_auto_enables_near_term_festival_lookup() -> None:
    settings = Settings(openai_api_key="test-key")

    tools = build_web_search_tools(settings, "東京都で直近1ヶ月ぐらいでお祭り何かありますか？")

    assert tools
    assert tools[0]["type"] == "web_search"


def test_web_search_tools_always_mode_provides_model_choice() -> None:
    settings = Settings(openai_api_key="test-key", openai_web_search_mode="always")

    tools = build_web_search_tools(settings, "夕飯の献立を考えて")

    assert tools
    assert tools[0]["type"] == "web_search"


def test_web_search_tools_off_mode_wins_over_enabled_flag() -> None:
    settings = Settings(
        openai_api_key="test-key",
        openai_web_search_enabled=True,
        openai_web_search_mode="off",
    )

    assert build_web_search_tools(settings, "今日のニュースを調べて") == []


def test_search_citations_support_sdk_objects_and_do_not_accept_local_files() -> None:
    citation = Item(type="url_citation", title="Official\nsource", url="https://example.com/news")
    response = Item(output=[Item(content=[Item(annotations=[citation, citation,
        Item(type="url_citation", url="file:///private/data")])])])
    text = append_response_citations("Result", response)
    assert text.count("https://example.com/news") == 1
    assert "Official source" in text
    assert "file:" not in text


def test_search_annotations_are_displayed_without_being_read_aloud() -> None:
    provider = OpenAIChatProvider.__new__(OpenAIChatProvider)
    provider.settings = Settings(openai_api_key="test-key")
    output = OpenAIChatOutput(text="調べた結果です。", spoken_text="", face="Neutral", animation="idle_normal", voice_style="normal", should_use_vision=False, memory_action="none", should_tts=True)
    def create(**kwargs):
        assert kwargs["store"] is False
        assert kwargs["tools"][0]["type"] == "web_search"
        return Item(output=[Item(type="message", content=[Item(type="output_text", text=output.model_dump_json(),
            annotations=[{"type":"url_citation","title":"Source","url":"https://example.com"}])])])
    provider.client = Item(responses=Item(create=create))
    request = ChatRequest(request_id="citations", message="Search the web", mode="work")
    result = provider._normalize_response(provider._generate_structured(request, []), request)
    assert "https://example.com" in result.text
    assert result.spoken_text == "調べた結果です。"


def _message(text, phase="final_answer", url=None):
    return {"type": "message", "role": "assistant", "id": "msg_1", "phase": phase, "status": "completed",
            "content": [{"type": "output_text", "text": text, "annotations": [] if not url else [
                {"type": "url_citation", "url": url, "title": "Rail", "start_index": 1, "end_index": 2}
            ]}]}


def _call(response, request, settings, calls):
    # Run the installed SDK (including phase-aware response deserialization)
    # entirely in memory. A failed request must not re-send the question.
    def handle(http_request):
        calls.append(json.loads(http_request.content))
        return httpx.Response(200, json={"id": "resp_1", "object": "response", "status": "completed", **response})

    provider = OpenAIChatProvider.__new__(OpenAIChatProvider)
    provider.settings = settings
    with OpenAI(api_key="fake", http_client=httpx.Client(transport=httpx.MockTransport(handle))) as client:
        provider.client = client
        return provider._generate_structured(request, [])


def _lookup_result():
    text = OpenAIChatOutput(text="1番線です。", spoken_text="1番線です。https://example.org/timetable",
                            face="Joy", animation="nod_small", memory_action="save").model_dump_json()
    return {"output": [
        _message("確認します。", phase="commentary", url="https://example.org/unrelated"),
        {"type": "web_search_call", "id": "ws_1", "status": "completed", "action": {"type": "search", "query": "timetable"}},
        _message(text, url="https://example.org/timetable"),
    ]}


@pytest.mark.parametrize("message", [
    "https://example.org/timetableを要約して",
    "この記事を要約して。https://example.org/timetable",
    "Summarize this page https://EXAMPLE.org/timetable#intro.",
    "/search https://example.org/timetable",
])
def test_link_summaries_use_the_requested_page_and_return_a_silent_source(message):
    calls = []
    response = _lookup_result()
    response["output"][1]["action"] = {"type": "open_page", "url": "https://example.org/timetable"}
    response["output"][-1]["content"][0]["annotations"] = []
    out = _call(response, ChatRequest(request_id="page", message=message), Settings(_env_file=None), calls)
    assert len(calls) == 1 and calls[0]["tool_choice"] == "required"
    assert "Open each requested URL" in calls[0]["instructions"]
    assert "https://example.org/timetable" in out.text
    assert out.spoken_text == "1番線です。"


@pytest.mark.parametrize("action", [
    {"type": "open_page", "url": "https://example.org/Timetable"},
    {"type": "open_page", "url": "https://example.org/timetable?id=2"},
    {"type": "search", "query": "timetable", "sources": [{"type": "url", "url": "https://example.org/timetable"}]},
])
def test_citation_or_search_result_cannot_claim_the_article_was_opened(action):
    response = _lookup_result()
    response["output"][1]["action"] = action
    calls = []
    request = ChatRequest(request_id="page", message="この記事を要約して https://example.org/timetable")
    with pytest.raises(OpenAIResponseError, match="page_unverified") as error:
        _call(response, request, Settings(_env_file=None), calls)
    assert len(calls) == 1 and "本文取得を確認できません" in error.value.detail("ja")


@pytest.mark.parametrize("link", [
    "https://user:PRIVATE@example.org/", "http://127.0.0.1/", "http://[::1]/", "http://localhost/",
    "https://printer.local/", "file:///tmp/yui-fixture/doc", "http://intranet/",
    "https://example.org/x?token=PRIVATE", "https://example.org/#access_token=PRIVATE",
    "https://example.org/reset/PRIVATE", "https://example.org/ok https://example.org/?X-Amz-Signature=PRIVATE",
    "https://example.org/okとhttps://localhost/xを比較して", "//10.0.1.1/service",
])
def test_private_links_never_trigger_automatic_or_explicit_lookup(link):
    settings = Settings(_env_file=None, openai_web_search_mode="always")
    calls = []
    for message in ("この記事を要約して " + link, "/search " + link):
        assert not build_web_search_tools(settings, message)
        with pytest.raises(OpenAIResponseError, match="restricted_url") as error:
            _call({}, ChatRequest(request_id="unsafe", message=message), settings, calls)
        assert "PRIVATE" not in error.value.detail("ja")
    assert not calls


def test_every_url_in_a_comparison_must_be_opened():
    first = "https://example.com/article-with-a-long-and-descriptive-public-title"
    second = "https://example.jp/item?id=5"
    request = ChatRequest(request_id="compare", message=f"{first}と{second}を比較して")
    response = _lookup_result()
    response["output"][1]["action"] = {"type": "open_page", "url": first}
    response["output"][-1]["content"][0]["annotations"] = []
    with pytest.raises(OpenAIResponseError, match="page_unverified"):
        _call(response, request, Settings(_env_file=None), [])
    response["output"].insert(2, {"type": "web_search_call", "id": "ws_2", "status": "completed",
                                  "action": {"type": "find_in_page", "pattern": "time", "url": second}})
    out = _call(response, request, Settings(_env_file=None), [])
    assert first in out.text and second in out.text


def test_web_search_source_fallback_is_separate_and_silent():
    response = _lookup_result()
    response["output"][-1]["content"][0]["annotations"] = []
    response["output"][1]["action"]["sources"] = [
        {"type": "url", "url": "https://example.org/weather?region=tokyo&utm_source=openai"},
        {"type": "url", "url": "https://example.org/weather?region=tokyo"},
        {"type": "url", "url": "oai-weather"},
        {"type": "url", "url": "file:///private/page"},
    ]
    calls = []
    answer = _call(response, ChatRequest(request_id="weather", message="明日の東京の天気は？"),
                   Settings(_env_file=None), calls)
    assert len(calls) == 1
    assert calls[0]["include"] == ["web_search_call.action.sources"]
    assert answer.text.count("https://example.org/weather") == 1
    assert "参照先（検索で参照）" in answer.text and "oai-weather" in answer.text
    assert "unrelated" not in answer.text and "private" not in answer.text
    assert answer.spoken_text == "1番線です。"


def test_answer_annotations_take_precedence_over_search_history():
    response = _lookup_result()
    response["output"][1]["action"]["sources"] = [{"type": "url", "url": "https://example.org/other"}]
    answer = append_response_citations("Result", response, "en")
    assert "Sources" in answer and "timetable" in answer
    assert "consulted" not in answer and "other" not in answer


def test_search_source_fallback_only_uses_completed_calls_and_known_feeds():
    failed = {"type": "web_search_call", "status": "failed",
              "action": {"sources": [{"type": "url", "url": "https://example.org/rejected"}]}}
    assert append_response_citations("Hello", {"output": [failed]}) == "Hello"
    successful = {"type": "web_search_call", "status": "completed", "action": {"sources": [
        "oai-finance", {"type": "oai-sports"}, {"type": "url", "url": "oai-weather"},
        "oai-weather", {"type": "unknown", "url": "oai-unknown"}, {"url": "https://user:pass@example.org"},
    ]}}
    result = append_response_citations("Result", {"output": [successful, failed]}, "en")
    assert "Sources consulted during search" in result
    assert all(result.count(feed) == 1 for feed in ("oai-weather", "oai-finance", "oai-sports"))
    assert "unknown" not in result and "example.org" not in result
    assert "https:" not in result


def test_completed_search_without_sources_discloses_absence_but_no_search_stays_silent():
    response = _lookup_result()
    response["output"][-1]["content"][0]["annotations"] = []
    assert "参照先が返りません" in append_response_citations("結果", response)
    assert "No sources" in append_response_citations("Result", response, "en")
    assert "No sources" in append_response_citations("Check https://example.org/user-link", response, "en")
    response["output"].pop(1)
    assert append_response_citations("結果", response) == "結果"


@pytest.mark.parametrize("question", ["明日の東京の気温は？", "京都駅から大阪駅の終電は？", "テレビの在庫は？"])
def test_daily_search_does_not_display_or_speak_unsupported_facts(question):
    response = _lookup_result()
    response["output"][-1]["content"][0]["annotations"] = []
    response["output"][1]["action"]["sources"] = ["oai-finance", {"type": "url", "url": "file:///private"}]
    calls = []
    out = _call(response, ChatRequest(request_id="unverified", message=question), Settings(_env_file=None), calls)
    assert len(calls) == 1 and "出典を確認できません" in out.text
    assert out.text == out.spoken_text and "1番線" not in out.text and out.memory_action == "none"


@pytest.mark.parametrize("question", ["明日の天気は？", "ここから新宿駅までの乗り換えは？", "近くの店にテレビの在庫はある？"])
@pytest.mark.parametrize("status", ["completed", "failed", "not_called", "with_sources"])
def test_auto_search_checks_sources_but_allows_clarification(question, status):
    response = _lookup_result()
    response["output"][-1]["content"][0]["annotations"] = []
    if status == "not_called":
        response["output"].pop(1)
        response["output"][-1]["content"][0]["text"] = OpenAIChatOutput(
            text="どの地域ですか？", face="Neutral", animation="idle_normal").model_dump_json()
    elif status == "with_sources":
        response["output"][1]["action"]["sources"] = [{"type": "url", "url": "https://example.org/verified"}]
    else:
        response["output"][1]["status"] = status
    calls = []
    out = _call(response, ChatRequest(request_id="auto", message=question), Settings(_env_file=None), calls)
    assert len(calls) == 1 and "tool_choice" not in calls[0]
    assert calls[0]["include"] == ["web_search_call.action.sources"]
    if status == "not_called":
        assert out.text == "どの地域ですか？"
    elif status == "with_sources":
        assert "https://example.org/verified" in out.text and "出典を確認できません" not in out.text
    else:
        assert "出典を確認できません" in out.text and out.text == out.spoken_text
        assert "1番線" not in out.text and out.memory_action == "none"


def test_duplicate_source_appendices_do_not_repeat_inline_links_or_drop_other_queries():
    body = ("電車は10時発です。([時刻表](https://rail.example.com/time))\n"
            "運賃はICカードの場合です。([料金](https://rail.example.com/fare?a=1&utm_source=openai&b=2))")
    text = body + ("\n\n出典：\n・時刻表 https://rail.example.com/time\n"
                   "・料金 https://rail.example.com/fare?a=1&b=2\n\nSources\n"
                   "[運賃](https://rail.example.com/fare?a=1&b=2&utm_source=openai)")
    response = {"output": [_message("unused", url="https://rail.example.com/time?utm_source=openai"),
                           _message("unused", url="https://rail.example.com/fare?a=1&b=2")]}
    assert append_response_citations(text, response) == body
    response["output"].append(_message("unused", url="https://rail.example.com/fare?a=1&b=3"))
    result = append_response_citations(text, response)
    assert result.startswith(body) and result.count("rail.example.com") == 3
    assert "b=3" in result


@pytest.mark.parametrize("message,mode,budget", [
    ("東京駅を出て新宿駅へ。乗り換えの案内をお願いします。", "talk", 4096),
    ("池袋駅から横浜駅までの乗換案内", "work", 6144),
    ("Look up the last train from Shibuya", "talk", 4096),
    (" /SEARCH　東京の桜", "work", 6144),
])
def test_explicit_search_uses_final_message_only(message, mode, budget):
    calls = []
    request = ChatRequest(request_id="route", message=message, mode=mode, secret=True)
    out = _call(_lookup_result(), request, Settings(_env_file=None), calls)
    assert len(calls) == 1
    payload = calls[0]
    assert payload["store"] is False and payload["tool_choice"] == "required"
    assert [tool["type"] for tool in payload["tools"]] == ["web_search"]
    assert payload["max_output_tokens"] == budget
    assert payload["text"]["format"]["strict"] is True
    if "SEARCH" in message:
        assert payload["input"][-1]["content"] == "東京の桜"
    assert "unrelated" not in out.text and out.text.count("https://example.org/timetable") == 1
    assert out.spoken_text == "1番線です。" and out.memory_action == "none"
    assert out.animation == "nod_small"


@pytest.mark.parametrize("mode,cap", [("talk", 420), ("work", 980), ("standard", 5000)])
def test_explicit_limits_and_implicit_search_choice(mode, cap):
    request = ChatRequest(request_id="example", message="格安SIMへの乗り換えを調べて", mode=mode)
    calls = []
    settings = Settings(_env_file=None, openai_max_output_tokens=cap, openai_work_max_output_tokens=cap)
    _call(_lookup_result(), request, settings, calls)
    assert calls[0]["max_output_tokens"] == cap
    assert "tool_choice" not in calls[0]


@pytest.mark.parametrize("message", [
    "今の日本の首相は誰？", "今日のドル円の為替を教えて", "What is the latest version of Unity?",
    "大阪で明日は傘が必要？", "新大阪駅から京都駅まで", "このメーカーの機種を比較して",
    "明日西船橋駅から千葉駅に8時着で", "明日、広島駅から福山駅へ午前９時着で",
    "東京の週末のイベントを挙げて", "昨日の野球の試合結果", "今日のニュースを要約して",
    "テレビが欲しいな。65インチで有機ELで日本製がいいな。評判がいいやつをリストアップしてくれ",
    "乗り換えを調べて。横浜から大宮まで", "東京駅から新宿駅への行き方", "東京駅から横浜駅までの乗り換え",
    "明日の東京の天気は？", "明日、京都は雨降る？",
    "新宿駅近くのカフェで評判のいいお店あるかな",
    "渋谷の図書館の営業時間を教えて", "山手線の運行状況は？",
    "大阪の店舗に在庫あるかな", "この型番の今の価格が知りたい",
    "List the best-rated 65-inch TVs made in Japan.",
    "What's the weather in Kyoto tomorrow?",
])
def test_daily_lookups_require_a_completed_search(message):
    calls = []
    _call(_lookup_result(), ChatRequest(request_id="daily", message=message), Settings(_env_file=None), calls)
    assert len(calls) == 1
    payload = calls[0]
    assert payload["tools"][0]["type"] == "web_search"
    assert payload["tool_choice"] == "required"
    assert payload["input"][-1]["content"] == message
    assert "Open each requested URL" not in payload["instructions"]
    assert "what could not be verified" in payload["instructions"]


@pytest.mark.parametrize("message,present,absent", [
    ("日本製のテレビを比較して", ("made in Japan", "label alternatives", "cite reviews", "Date prices", "country of manufacture"), "weather area"),
    ("東京駅から京都駅への乗り換えを教えて", ("origin", "destination", "direction", "departure vs arrival", "live status"), "made in Japan"),
    ("明日の大阪の天気は？", ("weather area", "local date", "current conditions", "probabilities"), "departure vs arrival"),
])
def test_daily_queries_only_include_the_relevant_search_rules(message, present, absent):
    calls = []
    _call(_lookup_result(), ChatRequest(request_id="daily", message=message), Settings(_env_file=None), calls)
    instructions = calls[0]["instructions"]
    assert all(phrase in instructions for phrase in present)
    assert absent not in instructions


@pytest.mark.parametrize("message", [
    "あれってどうやって手に入れるんだろう", "猫にひげがあるのはなぜ？",
    "そのあたりの事情を教えて", "The new headphones, what do you think?",
    "明日の天気教えて", "この辺で評判のいいお店を探して", "近くの店舗の営業時間は？",
])
def test_ordinary_questions_allow_model_choice_and_clarification(message):
    calls = []
    result = _lookup_result()
    result["output"] = result["output"][-1:]
    _call(result, ChatRequest(request_id="ask", message=message), Settings(_env_file=None), calls)
    assert calls[0]["tools"][0]["type"] == "web_search"
    assert "tool_choice" not in calls[0]
    assert "ask one brief question" in calls[0]["instructions"]


@pytest.mark.parametrize("message", [
    "検索不要。https://example.org/ を開かずにこの文章を要約して",
    "こんにちは。元気？", "今日はいい天気だね", "雨で疲れたな、コーヒー飲みたいな",
    "今日のニュースを題材に短い詩を書いて", "『東京の天気は？』を英語に訳して",
    "この文章を要約して。新型テレビの価格は？", "Hello, how are you today?",
    "Translate 'What is the weather in Tokyo?' into Japanese.",
    "検索せずに秋葉原でテレビを買うコツを教えて", "Web検索は不要。価格の決まり方を教えて",
])
def test_chat_and_local_tasks_send_no_search_tools_or_lookup_instructions(message):
    calls = []
    result = _lookup_result()
    result["output"] = result["output"][-1:]
    _call(result, ChatRequest(request_id="local", message=message), Settings(_env_file=None), calls)
    assert "tools" not in calls[0] and "tool_choice" not in calls[0] and "include" not in calls[0]
    assert "made in Japan" not in calls[0]["instructions"]
    assert calls[0]["max_output_tokens"] == 420


def test_search_disabled_and_no_query_are_handled_without_sending():
    calls = []
    disabled = Settings(_env_file=None, openai_web_search_mode="off")
    for message, error in [("/search", "missing_query"), ("/search 東京", "search_off")]:
        with pytest.raises(OpenAIResponseError, match=error):
            _call({}, ChatRequest(request_id="skip", message=message), disabled, calls)
    assert not calls
    always = Settings(_env_file=None, openai_web_search_mode="always")
    assert not build_web_search_tools(always, "時刻表を検索しないで")
    assert not build_web_search_tools(disabled, "駅の時刻表を調べて")


@pytest.mark.parametrize("response,reason", [
    ({"status": "incomplete", "incomplete_details": {"reason": "max_output_tokens"},
      "output": [_message('{"text":"PRIVATE')]}, "max_output_tokens"),
    ({"output": [{"type": "message", "role": "assistant", "content": [{"type": "refusal", "refusal": "PRIVATE"}]}]}, "refusal"),
    ({"output": [{"type": "web_search_call", "status": "completed"}, _message("PRIVATE", phase="commentary")]}, "no_answer"),
    ({"output": [_message("PRIVATE")]}, "no_search"),
    ({"output": [{"type": "web_search_call", "status": "completed"}, _message("PRIVATE")]}, "invalid"),
])
def test_incomplete_and_missing_search_never_echo_payload(response, reason):
    calls = []
    with pytest.raises(OpenAIResponseError, match=reason) as err:
        _call(response, ChatRequest(request_id="fail", message="/search PRIVATE"), Settings(_env_file=None), calls)
    assert "PRIVATE" not in str(err.value)
    assert "PRIVATE" not in err.value.detail("ja")
    assert len(calls) == 1


@pytest.mark.anyio
@pytest.mark.parametrize("error,expected", [
    (OpenAIResponseError("max_output_tokens"), "出力上限"),
    (OpenAIResponseError("PRIVATE"), "読み取れません"),
    (ChatProviderError("PRIVATE"), "Chat provider request failed."),
])
async def test_chat_route_only_exposes_safe_known_messages(error, expected, monkeypatch):
    async def fail(*args, **kwargs):
        raise error
    monkeypatch.setattr(routes.ProviderRouter, "chat", lambda self: Item(name="openai", generate=fail))
    with pytest.raises(HTTPException) as err:
        await routes.chat(
            ChatRequest(request_id="private", message="PRIVATE", secret=True),
            settings=Settings(_env_file=None),
            repository=Item(list_recent_messages=lambda *args, **kwargs: []),
            memory_repository=Item(search=lambda *args: [], list_recent=lambda **kwargs: []),
        )
    assert err.value.status_code == 502
    assert expected in err.value.detail and "PRIVATE" not in err.value.detail
