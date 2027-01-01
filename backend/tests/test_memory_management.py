import sqlite3
import pytest
from app.db.sqlite import initialize_database
from app.db.repositories import MemoryRepository
from app.models.memory import MemorySaveRequest, MemorySearchRequest, MemoryScope
from app.api.routes import memory_update, memory_delete
from fastapi import HTTPException


def test_memory_scope_edit_delete_and_legacy_migration(tmp_path):
    path = tmp_path / 'memories.db'
    with sqlite3.connect(path) as db:
        db.execute("CREATE TABLE memories (id INTEGER PRIMARY KEY, user_id TEXT, content TEXT, importance INTEGER, tags_json TEXT, created_at TEXT, updated_at TEXT)")
        db.execute("INSERT INTO memories VALUES (1,'alice','legacy',3,'[]','old','old')")
    url = 'sqlite:///' + str(path)
    initialize_database(url)
    initialize_database(url)
    repo = MemoryRepository(url)
    assert repo.list_recent('alice')[0].content == 'legacy'
    assert repo.list_recent('alice', character_id='avatar-a') == []
    item = repo.save(MemorySaveRequest(user_id='alice', character_id='avatar-a', content='tea'))
    for user, avatar in [('bob', 'avatar-a'), ('alice', 'avatar-b'), ('alice', None)]:
        assert repo.search(MemorySearchRequest(user_id=user, character_id=avatar, query='tea')) == []
        with pytest.raises(HTTPException) as error:
            memory_update(int(item.id), MemorySaveRequest(user_id=user, character_id=avatar, content='overwrite'), repo)
        assert error.value.status_code == 404
        with pytest.raises(HTTPException):
            memory_delete(int(item.id), MemoryScope(user_id=user, character_id=avatar), repo)
    updated = memory_update(int(item.id), MemorySaveRequest(user_id='alice', character_id='avatar-a', content='coffee', importance=5, tags=['drink']), repo)
    assert updated.content == 'coffee'
    assert repo.list_recent('alice', character_id='avatar-a')[0].tags == ['drink']
    assert memory_delete(int(item.id), MemoryScope(user_id='alice', character_id='avatar-a'), repo) == {'deleted': True}
    assert repo.list_recent('alice', character_id='avatar-a') == []
    assert repo.list_recent('alice')[0].content == 'legacy'


def test_memory_pages_do_not_omit_or_repeat_rows(tmp_path):
    url = 'sqlite:///' + str(tmp_path / 'pages.db')
    initialize_database(url)
    repo = MemoryRepository(url)
    for i in range(25):
        repo.save(MemorySaveRequest(user_id='u', character_id='c', content=f'item-{i}'))
    first = repo.search(MemorySearchRequest(user_id='u', character_id='c', query='', limit=20))
    second = repo.search(MemorySearchRequest(user_id='u', character_id='c', query='', limit=20, offset=20))
    assert len(first) == 20 and len(second) == 5
    assert len({item.id for item in first + second}) == 25


def test_chat_auto_memory_survives_repository_restart_and_stays_with_character(tmp_path, monkeypatch):
    import asyncio
    from app.api import routes
    from app.core.config import Settings
    from app.db.repositories import ChatRepository
    from app.models.chat import ChatRequest, ChatResponse

    url = 'sqlite:///' + str(tmp_path / 'auto-memory.db')
    initialize_database(url)
    seen = []

    class Provider:
        name = 'test'
        async def generate(self, request, history):
            seen.append((request.context.extra or {}).get('memories', []))
            return ChatResponse(text='remembered', memory_action='save')

    monkeypatch.setattr(routes.ProviderRouter, 'chat', lambda self: Provider())
    asyncio.run(routes.chat(ChatRequest(request_id='save-a', user_id='u', character_id='a', session_id='s', message='I like tea'),
                      Settings(database_url=url), ChatRepository(url), MemoryRepository(url)))
    reopened = MemoryRepository(url)
    assert reopened.list_recent('u', character_id='a')[0].content == 'User said: I like tea'
    assert reopened.list_recent('u', character_id='b') == []
    asyncio.run(routes.chat(ChatRequest(request_id='recall-a', user_id='u', character_id='a', session_id='s2', message='What do I like?'),
                      Settings(database_url=url), ChatRepository(url), reopened))
    assert seen[-1][0]['content'] == 'User said: I like tea'
    count = len(reopened.list_recent('u', character_id='a'))
    asyncio.run(routes.chat(ChatRequest(request_id='secret-a', user_id='u', character_id='a', session_id='s', message='private', secret=True),
                      Settings(database_url=url), ChatRepository(url), reopened))
    assert seen[-1][0]["content"] == "User said: What do I like?"
    assert len(reopened.list_recent('u', character_id='a')) == count


def test_realtime_character_memory_isolation_and_secret_no_write(tmp_path):
    from app.core.config import Settings
    from app.db.repositories import ChatRepository
    from app.providers.openai_realtime import RealtimeProvider
    url = 'sqlite:///' + str(tmp_path / 'realtime.db')
    initialize_database(url)
    memory = MemoryRepository(url)
    memory.save(MemorySaveRequest(user_id='u', character_id='a', content='chicken curry'))
    memory.save(MemorySaveRequest(user_id='u', character_id='b', content='quiet girl'))
    chat = ChatRepository(url)
    provider = RealtimeProvider(Settings(database_url=url), chat, memory)
    context = provider._with_realtime_context('personality A', 'u', 'voice', 'a', True)
    assert 'chicken curry' in context and 'quiet girl' not in context
    provider._save_realtime_turn('u', 'remember secret', 'ok', 'voice', 'a', True)
    assert chat.list_recent_messages('u', character_id='a') == []
    assert len(memory.list_recent('u', character_id='a')) == 1
    provider._save_realtime_turn('u', '覚えて ordinary A', 'ok', 'voice', 'a', False)
    assert len(chat.list_recent_messages('u', character_id='a')) == 2
    assert chat.list_recent_messages('u', character_id='b') == []
    assert len(memory.list_recent('u', character_id='a')) == 2


@pytest.mark.parametrize('provider_name', ['openai', 'lmstudio', 'xai'])
def test_all_chat_providers_receive_existing_character_memory_in_secret_mode(provider_name):
    from app.core.config import Settings
    from app.models.chat import ChatRequest, RequestContext
    from app.providers.openai_chat import OpenAIChatProvider
    from app.providers.lmstudio_chat import LMStudioChatProvider
    from app.providers.xai_chat import XAIChatProvider
    settings = Settings(openai_api_key='test', xai_api_key='test')
    request = ChatRequest(request_id='r', user_id='u', message='What do I like?', secret=True,
                          context=RequestContext(extra={'character_memory': 'I prefer chicken curry'}))
    if provider_name == 'openai':
        provider = OpenAIChatProvider.__new__(OpenAIChatProvider)
        provider.settings = settings
        payload = provider._current_user_input(request)
    else:
        provider = (LMStudioChatProvider if provider_name == 'lmstudio' else XAIChatProvider)(settings)
        payload = provider._current_user_message(request)
    assert 'chicken curry' in str(payload)


def test_legacy_translation_does_not_read_avatar_or_session_history(tmp_path):
    from app.db.repositories import ChatRepository
    from app.models.chat import ChatResponse
    url = 'sqlite:///' + str(tmp_path / 'translations.db')
    initialize_database(url)
    chat = ChatRepository(url)
    for i, (character, session) in enumerate([(None, None), ("avatar-a", None), (None, "s")]):
        chat.save_chat_turn(request_id=str(i), user_id="u", character_id=character, session_id=session,
                            user_message=f"text-{i}", response=ChatResponse(text=f"reply-{i}"),
                            provider="fake", model="fake", usage_metadata={"mode": "translate"})
    texts = chat.list_recent_messages_by_mode("u", "translate")
    assert [x["content"] for x in texts] == ["text-0", "reply-0"]


@pytest.mark.anyio
@pytest.mark.parametrize("character,secret", [(None, False), ("avatar-a", False), (None, True)])
async def test_stream_translation_only_sends_eligible_translation_history(tmp_path, monkeypatch, character, secret):
    import asyncio
    import json
    from unittest.mock import AsyncMock
    from app.core.config import Settings
    from app.db.repositories import ChatRepository
    from app.providers.openai_realtime import RealtimeProvider

    url = 'sqlite:///' + str(tmp_path / 'stream.db')
    initialize_database(url)
    memory = MemoryRepository(url)
    memory.save(MemorySaveRequest(user_id="u", character_id=character, content="personal memo"))
    chat = ChatRepository(url)
    provider = RealtimeProvider(Settings(_env_file=None, database_url=url, openai_api_key="fake"), chat, memory)
    provider._save_realtime_turn("u", "ordinary dialogue", "ok", "voice", character)
    provider._save_realtime_turn("u", "remember a word", "単語を覚えて", "translate")
    provider._save_realtime_turn("u", "覚えて", "remember", "translate", "avatar-a")

    unity, upstream = AsyncMock(), AsyncMock()
    unity.receive_json.side_effect = [{"type": "start", "mode": "translate", "user_id": "u",
                                       "character_id": character, "secret": secret}, {"type": "close"}]
    upstream.recv.side_effect = asyncio.Event().wait
    monkeypatch.setattr(provider, "_connect", AsyncMock(return_value=upstream))
    await provider.relay_unity_stream(unity)
    instructions = json.loads(upstream.send.call_args.args[0])["session"]["instructions"]
    assert "personal memo" not in instructions and "ordinary dialogue" not in instructions
    assert ("remember a word" in instructions) == (character is None and not secret)
    assert "Source: 覚えて" not in instructions
    for scope in (None, "avatar-a"):
        notes = memory.list_recent("u", character_id=scope)
        assert [note.content for note in notes] == (["personal memo"] if scope == character else [])


def test_memory_search_matches_percent_underscore_and_long_text_literally(tmp_path):
    url = 'sqlite:///' + str(tmp_path / 'symbols.db')
    initialize_database(url)
    repo = MemoryRepository(url)
    for text in ["50%_off", "50th offer", "unrelated"]:
        repo.save(MemorySaveRequest(content=text))
    assert repo.search(MemorySearchRequest(query="あ" * 20000)) == []
    for query in ["%", "_", "50%_OFF"]:
        assert [it.content for it in repo.search(MemorySearchRequest(query=query))] == ["50%_off"]


@pytest.fixture
def synthetic_chat(tmp_path, monkeypatch):
    import asyncio
    from app.api import routes
    from app.core.config import Settings
    from app.db.repositories import ChatRepository
    from app.models.chat import ChatRequest, ChatResponse
    url = 'sqlite:///' + str(tmp_path / 'regular.db')
    initialize_database(url)
    calls = []

    class Provider:
        name = "fake"
        async def generate(self, request, history):
            calls.append(request.request_id)
            await asyncio.sleep(0)
            return ChatResponse(text="ok", memory_action="save")

    monkeypatch.setattr(routes.ProviderRouter, "chat", lambda self: Provider())
    memories = MemoryRepository(url)

    async def send(message, **kwargs):
        return await routes.chat(ChatRequest(request_id="repeat", message=message, **kwargs),
                                 Settings(_env_file=None, database_url=url), ChatRepository(url), memories)
    return send, memories, calls


@pytest.mark.anyio
async def test_oversize_memory_does_not_break_a_completed_chat(synthetic_chat):
    send, memories, _ = synthetic_chat
    assert (await send("a" * 20000)).text == "ok"
    assert not memories.list_recent("local_user")


@pytest.mark.anyio
async def test_duplicate_chat_saves_one_note_and_rejects_reused_ids(synthetic_chat):
    import asyncio
    send, memories, calls = synthetic_chat
    await asyncio.gather(send("tea"), send("tea"))
    assert len(memories.list_recent("local_user")) == 1
    count = len(calls)
    assert count == 1
    for message, kwargs in [("coffee", {}), ("tea", {"user_id": "other"}), ("tea", {"session_id": "other"})]:
        with pytest.raises(HTTPException) as error:
            await send(message, **kwargs)
        assert error.value.status_code == 409
    assert len(calls) == count


def test_isolated_translation_never_queries_a_placeholder_user_or_stores_response(monkeypatch):
    from types import SimpleNamespace
    from app.core.config import Settings
    from app.providers import openai_realtime

    sent = []
    def capture(**kwargs):
        sent.append(kwargs)
        return SimpleNamespace(output_text="translated")

    monkeypatch.setattr(openai_realtime, "OpenAI", lambda **kwargs:
                        SimpleNamespace(responses=SimpleNamespace(create=capture)))
    provider = openai_realtime.RealtimeProvider(Settings(_env_file=None))
    monkeypatch.setattr(provider, "_translation_context_text", lambda user_id: "unexpected history")
    assert provider._translate_text_for_realtime("input", None) == "translated"
    assert sent[0]["input"] == "input"
    assert sent[0]["store"] is False


@pytest.mark.anyio
async def test_matching_retry_reuses_reply_but_secret_bypasses_cache(synthetic_chat):
    send, memories, calls = synthetic_chat
    await send("tea")
    await send("tea")
    assert len(calls) == 1
    await send("private", secret=True)
    assert len(calls) == 2
    assert [item.content for item in memories.list_recent("local_user")] == ["User said: tea"]


@pytest.mark.anyio
async def test_parallel_ordinary_chat_does_not_reuse_another_users_reply(synthetic_chat):
    import asyncio
    send, memories, calls = synthetic_chat
    first, conflict = await asyncio.gather(
        send("tea"), send("tea", user_id="another"), return_exceptions=True)
    assert first.text == "ok"
    assert isinstance(conflict, HTTPException) and conflict.status_code == 409
    assert not memories.list_recent("another")
    assert calls == ["repeat"]


@pytest.mark.anyio
async def test_cancelled_chat_allows_pending_retry(synthetic_chat):
    import asyncio
    send, memories, calls = synthetic_chat
    first = asyncio.create_task(send("tea"))
    await asyncio.sleep(0)
    retry = asyncio.create_task(send("tea"))
    first.cancel()
    with pytest.raises(asyncio.CancelledError):
        await first
    assert (await asyncio.wait_for(retry, 2)).text == "ok"
    assert calls == ["repeat", "repeat"]
    assert len(memories.list_recent("local_user")) == 1
