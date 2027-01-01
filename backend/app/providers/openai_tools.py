import re
from typing import Any
from urllib.parse import unquote, urlsplit

from app.core.config import Settings


SEARCH_COMMAND = re.compile(r"^\s*/search(?:\s+|$)", re.IGNORECASE)
_NO_WEB = re.compile(
    r"(?:検索|調べ)(?:は?しない|せず|ないで|ずに|なくて|しなくて|は?不要|はいらない|なし|禁止)|"
    r"(?:ウェブ|ネット|web)(?:検索)?(?:は?不要|なし|を?使わ)|"
    r"開かず|開かないで|アクセスせず|オフラインで|手元の資料だけ|添付だけ|検索を使わ|"
    r"without (?:searching|browsing|web)|offline only|no web|(?:don['’]t|do not|no) (?:web )?(?:search|browse|look up|open)"
)
_LOCAL_TASK = re.compile(
    r"翻訳して|訳して|に訳す|英訳|和訳|に翻訳|言い換え|添削|校正して|書き直して|"
    r"(?:物語|小説|詩|歌詞|作文|台本|短歌|俳句|例文|メール|手紙|文章|コード|プログラム)(?:を|に)?.{0,8}(?:書いて|作って|考えて|作成)|"
    r"(?:この|以下の|次の)(?:文章|本文|文|テキスト|資料|内容).{0,20}(?:要約|まとめて)|"
    r"\b(?:translate|rewrite|proofread|paraphrase|summari[sz]e|write (?:a|an|me) )\b"
)
_SMALL_TALK = re.compile(
    r"(?:おはよう|こんにちは|こんばんは|やあ|お疲れ|ありがとう|はじめまして)?[、。！!\s]*"
    r"(?:今日(?:は|も|の)?|最近)?(?:元気|お元気|調子(?:は)?どう|何してる|何してた|暇|疲れた|眠い|雑談しよう|話そう|いい天気)"
    r"(?:ですか|なの|かな|だね|だな|ね|な|よ)?[。！？!?〜\s]*|"
    r"(?:hi|hello|hey)?[!, .]*(?:how are you|what['’]s up|how['’]s it going)(?: today)?[?!. ]*"
)
# A conversational question or request can use the tool even if we do not
# recognize its subject. Offering a tool leaves the call up to the model.
_QUESTION = re.compile(
    r"[?？]|教えて|知りたい|知ってる|気にな(?:る|って)|どう(?:なの|やって|したら|かな)|何時|いくら|どこ|どれ|どんな|いつまで|"
    r"あるかな|ないかな|ですか|ますか|探し|探す|見つけ|挙げて|おすすめ|オススメ|お勧め|お薦め|"
    r"比較|比べて|選んで|リストアップ|候補|案内|お願い|頼む|調べ|検索|紹介して|"
    r"行くには|行き方|あるとこ|詳しく|どっち|"
    r"\b(?:what|which|where|when|who|how|why|tell me|recommend\w*|find|list|compare|search|look up|lookup)\b"
)
_CURRENT = re.compile(
    r"天気|気温|天候|降水|雨(?:が?降|の予報)|台風|予報|ニュース|速報|営業時間|何時まで|何時から開|開店|閉店|"
    r"営業(?:中|して)|空席|混雑状況|在庫|入荷|品切れ|最安|価格|値段|株価|為替|相場|発売日|運行|遅延|運休|"
    r"時刻表|終電|始発|\b(?:weather|forecast|news|opening hours|open now|in stock|prices?|train schedules?|"
    r"(?:last|first) train|delays?)\b|開催日|試合結果|最新(?:版|情報)|\b(?:latest version|exchange rates?|stock prices?)\b|"
    r"(?:今の|現在の|現職の|current ).{0,40}(?:首相|大統領|総理|知事|社長|ceo|president|prime minister)"
)
_TRANSIT = re.compile(r"乗り?[換替]え?|乗りかえ|乗り継ぎ|行き方|行くには|経路|ルート|\b(?:directions|transfer|train)\b")
_OPTIONS = re.compile(
    r"評判|口コミ|レビュー|人気|買いたい|買うなら|欲しい|最新|日本製|型番|機種|製品|商品|"
    r"インチ|円以内|万円|テレビ|スマホ|パソコン|イヤホン|店舗|お店|飲食店|レストラン|カフェ|ホテル|イベント|祭り|花火|"
    r"\b(?:reviews?|best[- ]rated|top[- ]rated|products?|buy|restaurants?|cafes?|hotels?|shops?|stores?|events?|festivals?)\b"
)
_SELECTION = re.compile(
    r"探し|見つけ|選んで|リストアップ|候補|比較|比べて|挙げて|紹介して|おすすめ|オススメ|お勧め|お薦め|"
    r"\b(?:recommend\w*|compare|find|list|suggest)\b"
)
# Leave room to ask a single clarification before calling a location tool.
_UNSPECIFIED_PLACE = re.compile(
    r"ここ(?:から|の近く|ら辺)|近所|今いる|現在地|この辺|^近く(?:の|に|で)|\bnear me\b|"
    r"^(?:(?:今日|明日|明後日|今週|週末|今|これから|今夜)(?:の|は|って|、)?)?(?:お?天気|気温|雨|降水確率|傘|雪)|"
    r"^(?:乗り?換え?案内|終電|始発|次の電車|時刻表)(?:を|は)?(?:教えて|調べて|お願い(?:します)?)?[?？。!！ ]*$|"
    r"^(?:will it rain|do i need an umbrella)(?: today| tomorrow)?[?!. ]*$|"
    r"^(?:what['’]s |what is |how['’]s |how is )?(?:the )?(?:weather|forecast)(?: today| tomorrow)?[?!. ]*$"
)

# Turn-specific advice is shared by hosted search and clients providing their
# own excerpts. These tests do not grant permission to send anything.
_WEATHER = re.compile(
    r"天気|気温|天候|降水|雨(?:が?降|の予報)|台風|積雪|傘(?:は|が|って|を)?(?:いる|要る|必要|持って)|"
    r"(?:今日|明日|今夜|週末).{0,18}(?:雨|雪)|\b(?:weather|forecast|will it rain|need an umbrella)\b"
)
_RAIL = re.compile(
    r"電車|新幹線|路線|始発|終電|時刻表|運行|運休|(?:駅|線).{0,20}(?:発|着|遅れ|遅延)|"
    r"乗り?換え?案内|\b(?:trains?|subway|railway|last bus|bus schedule|public transit)\b"
)
_STATION_PAIR = re.compile(r"駅.{0,24}(?:から|発|出て).{1,38}駅")
_TRIP_DETAIL = re.compile(r"\d(?:時|[:：])|始発|終電|乗換|乗り換え|電車で|何分|何時|何線")
_SWITCH_SERVICE = re.compile(r"スマホ|携帯|キャリア|格安sim|通信会社|回線|プロバイダ|機種変|simカード|\b(?:sim|carrier|mobile plan)\b")
_SHOPPING = re.compile(
    r"型番|メーカー|国産|日本製|製造国|製品|機種|商品|インチ|予算|万円|円以[下内]|有機EL|テレビ|スマホ|イヤホン|"
    r"パソコン|在庫|品切れ|入荷|最安|価格|値段|口コミ|レビュー|買いたい|買うなら|家電|格安sim|"
    r"\b(?:made in|inch|models?|specs?|products?|reviews?|buy|budget|prices?|in stock|oled|laptop|headphones|phone)\b", re.I
)
_DAILY_RULES = {
    "weather": " Give weather area, local date, issue time and units. Separate current conditions from forecasts, rainfall amounts from probabilities by time window. Never assume GPS.",
    "transit": " Check origin, destination, direction, local service date and departure vs arrival time. Distinguish timetables from live status. Give lines and transfers. Exact times, platforms and fares need dated evidence.",
    "product": " Verify exact model, specs and country of manufacture with manufacturer evidence. A Japanese brand cannot prove made in Japan. Exclude uncertain matches or label alternatives. Date prices and stock by seller, cite reviews separately.",
}


def daily_topics(text: str) -> tuple[str, ...]:
    text = text.strip().lower()
    if _LOCAL_TASK.search(text) or _SMALL_TALK.fullmatch(text):
        return ()
    if not _QUESTION.search(text) and re.search(r"(?:だった|失敗した|遅れた|疲れた|買った|だね|だよ|だな)[よねなぁ〜ー。！! ]*$", text):
        return ()
    topics = []
    if _WEATHER.search(text):
        topics.append("weather")
    if _STATION_PAIR.search(text) or (not _SWITCH_SERVICE.search(text) and (
        _RAIL.search(text) or (_TRANSIT.search(text) and re.search(r"駅|バス|から.{1,40}(?:へ|まで)|\bfrom .+ to\b", text))
    )):
        topics.append("transit")
    if _SHOPPING.search(text):
        topics.append("product")
    return tuple(topics)


def daily_guidance(text: str, *, grounded: bool) -> str:
    topics = daily_topics(text)
    if not topics:
        return ""
    basis = (" Use only supported facts. Ask for essential missing inputs. Mark unsupported details as unverified." if grounded else
             " No live lookup. Say what remains unverified. Give general advice only or use the user's supplied data."
             " Never claim current facts, recent reviews, exact schedules or prices from memory.")
    if not grounded and _NO_WEB.search(text.lower()):
        return basis
    return basis + "".join(_DAILY_RULES[key] for key in topics)


def live_answer_unavailable(text: str, language_code: str) -> str:
    """Do not give an unaided model a chance to invent specific live data.

    Allow general advice, transformations and interpretation of supplied data.
    The caller has already ruled out an authorized source for this turn.
    """
    value = text.strip().lower()
    en = language_code == "en"
    if SEARCH_COMMAND.match(value):
        return ("Web search isn't available here. Please provide the search results."
                if en else "この接続では検索できません。検索結果を貼り付けてもらえれば、その内容を確認できます。")
    if re.search(
        r"仕組み|決まり方|選び方|コツ|一般的|とは|なぜ|仮に|例として|この(?:表|時刻表|資料)|以下の|次の資料|"
        r"貼り付け|添付|見方|計算|服装|持ち物|https?://|\n|\b(?:explain|why|example|given|provided|calculate)\b", value
    ):
        return ""
    topics = daily_topics(value)
    if "weather" in topics and (_QUESTION.search(value) or re.search(r"(?:天気|気温|予報|降水確率|傘いる|weather|forecast)$", value)):
        return ("I can't check live weather here. Share a forecast with the location and local date."
                if en else "この接続では天気を確認できません。地域と日付が分かる予報を貼ってもらえれば、内容を確認できます。")
    if "transit" in topics and re.search(r"終電|始発|何時|時刻表|運行|運休|遅れ|遅延|次の電車|乗り?換え?案内|\d+時|\d+:\d+|\b(?:when|last|first|delay|schedule)\b", value):
        return ("I can't verify train times or delays here. Share a timetable and the trip date and route."
                if en else "この接続では当日の発着時刻や遅れを確認できません。区間と日付が分かる時刻表があれば確認できます。")
    if "product" in topics and re.search(r"在庫|入荷|最安|品切れ|(?:今|本日|現在|最新).{0,20}(?:価格|値段)|\b(?:in stock|current price|cheapest)\b", value):
        return ("I can't verify stock or prices here. Share the exact model and shop listing."
                if en else "この接続では在庫や最新価格を確認できません。型番と販売店の情報があれば比較できます。")
    return ""


# Same policy as YuiWebSearchPolicy. These links are passed only to the hosted
# web tool. No DNS resolution, HTTP request, or redirect handling on the PC.
_URL_TOKEN = re.compile(
    r'(?:[a-z][a-z0-9+.-]{0,15}://|file:/|//(?=[a-z0-9\[])|www\.)(?:(?![と,;]https?://)[^\s<>"「」『』【】、。！？])*', re.I
)
_PAGE_INTENT = re.compile(
    r"要約|まとめて|内容|読んで|開いて|記事|ページ|サイト|リンク先|調べて|比較|確認して|翻訳|訳して|"
    r"\b(?:summari[sz]e|read|open|article|page|link|compare|translate|review)\b", re.I
)
_NEWS_BRIEF = re.compile(
    r"^(?:今日|本日|今週|最新|直近|昨日).{0,24}ニュース(?:を|の)?(?:要約|まとめ)|"
    r"^summari[sz]e (?:the )?(?:latest|today['’]s) .{0,32}(?:news|headlines)", re.I
)


def _clean_url(token: str) -> str:
    return re.sub(r"(?:を|の|に|と)(?:要約|まとめ|内容|記事|ページ|翻訳|読んで|開いて|確認|比較|訳して).*$",
                  "", token.rstrip(")）.,]!?\'"))


def _public_url(url: str) -> bool:
    try:
        parsed = urlsplit(url)
        if parsed.scheme not in ("https", "http") or parsed.username is not None or not parsed.hostname:
            return False
        if parsed.port not in (None, 443 if parsed.scheme == "https" else 80) or "\\" in url or "%" in parsed.netloc:
            return False
        host = parsed.hostname.encode("idna").decode("ascii").rstrip(".")
    except (UnicodeError, ValueError):
        return False
    if not re.fullmatch(r"(?:[a-z0-9-]+\.)+[a-z][a-z0-9-]+", host) or re.search(
        r"\.(?:local|localhost|localdomain|internal|lan|home|arpa|onion|corp|private|ts\.net)$", host
    ):
        return False
    if re.search(r"://|/(?:reset[\w-]*|auth|oauth|login|invite|share|token|secret|session|private)(?:[/;=]|$)|[a-z0-9]{40,}",
                 unquote(parsed.path), re.I):
        return False
    return (not parsed.fragment or bool(re.fullmatch(r"[\w.-]{1,40}", parsed.fragment))) and (
        not parsed.query or all(re.fullmatch(
            r"(?:id|p|page|v|article|lang|utm_source|utm_medium|utm_campaign)=[a-z0-9._-]{1,36}", param, re.I
        ) for param in parsed.query.split("&"))
    )


def has_restricted_url(text: str) -> bool:
    return any(not _public_url(_clean_url(m.group())) for m in _URL_TOKEN.finditer(text))


def page_targets(text: str) -> list[str]:
    targets = []

    def collect(match: re.Match) -> str:
        url = _clean_url(match.group())
        targets.append(url)
        return match.group()[len(url):]

    remaining = _URL_TOKEN.sub(collect, SEARCH_COMMAND.sub("", text, count=1))
    return targets if not remaining.strip() or _PAGE_INTENT.search(remaining) else []


def requires_search(text: str) -> bool:
    """High confidence only, after the request's tool settings and opt-outs."""
    if _NO_WEB.search(text.lower()) or has_restricted_url(text):
        return False
    if SEARCH_COMMAND.match(text) or page_targets(text) or _NEWS_BRIEF.search(text.strip()):
        return True
    text = text.strip().lower()
    if _UNSPECIFIED_PLACE.search(text) or _LOCAL_TASK.search(text) or _SMALL_TALK.fullmatch(text):
        return False
    if _CURRENT.search(text):
        return True
    topics = daily_topics(text)
    if "weather" in topics or "transit" in topics or ("product" in topics and _SELECTION.search(text)):
        return True
    return bool(_OPTIONS.search(text) and (
        _SELECTION.search(text) or re.search(r"評判|口コミ|レビュー|店舗|お店|レストラン|カフェ|ホテル|祭り|イベント|花火", text)
    ))


def build_web_search_tools(settings: Settings, text: str) -> list[dict[str, Any]]:
    if not should_offer_web_search(settings, text):
        return []

    location: dict[str, str] = {"type": "approximate"}
    if settings.openai_web_search_country:
        location["country"] = settings.openai_web_search_country
    if settings.openai_web_search_city:
        location["city"] = settings.openai_web_search_city
    if settings.openai_web_search_region:
        location["region"] = settings.openai_web_search_region
    if settings.openai_web_search_timezone:
        location["timezone"] = settings.openai_web_search_timezone

    tool: dict[str, Any] = {
        "type": "web_search",
        "search_context_size": settings.openai_web_search_context_size,
    }
    if len(location) > 1:
        tool["user_location"] = location
    return [tool]


def should_offer_web_search(settings: Settings, text: str) -> bool:
    if not settings.openai_web_search_enabled:
        return False

    mode = settings.openai_web_search_mode
    if mode == "off":
        return False
    text = text.strip().lower()
    if not text or _NO_WEB.search(text) or has_restricted_url(text):
        return False
    if mode == "always" or SEARCH_COMMAND.match(text) or page_targets(text) or _NEWS_BRIEF.search(text):
        return True
    if _SMALL_TALK.fullmatch(text) or _LOCAL_TASK.search(text):
        return False
    if _STATION_PAIR.search(text) and _TRIP_DETAIL.search(text):
        return True
    if _QUESTION.search(text) or re.search(r"誰|何円|最新(?:版|情報)|試合結果|\b(?:latest version|exchange rates?|stock prices?)\b", text):
        return True
    if re.search(r"(?:傘(?:は|が)?(?:いる|要る|必要)|雨降る|次の電車|(?:駅|線)の遅延|駅から.{1,30}駅(?:まで|へ)?|何時[発着])[。!！ ]*$", text):
        return True
    # Keep telegraphic requests such as "東京 明日の天気" and "渋谷の終電".
    return bool(
        re.search(r"(?:天気|予報|営業時間|在庫|時刻表|乗り?換え?|ルート|経路|終電|始発|ニュース|価格|運行状況|"
                  r"気温|評判|口コミ|イベント|祭り|スケジュール|地図|開催日|発売日|最安値|株価|為替)[はを。!！ ]*$", text)
        or re.search(r"\b(?:weather|forecast|news|prices?|directions|map|upcoming events)\b", text)
    )


def _read(item: Any, key: str, default: Any = None) -> Any:
    return item.get(key, default) if isinstance(item, dict) else getattr(item, key, default)


def final_messages(response: Any) -> list[Any]:
    messages = [
        item for item in _read(response, "output", []) or []
        if _read(item, "type", "message") == "message" and _read(item, "role", "assistant") == "assistant"
    ]
    # Older Responses models omit phase. Never concatenate commentary and JSON.
    final = [m for m in messages if _read(m, "phase") == "final_answer"]
    return final or [m for m in messages if not _read(m, "phase")]


_SOURCE_URL = re.compile(r"https?://[^\s<>\[\]\"。、「」！？]+", re.I)
_SOURCE_HEADING = re.compile(r"(?:出典|参考資料|参考リンク|参照先|sources?|references?)", re.I)
_FEEDS = {
    "oai-weather": ("天気データ", "Weather data"),
    "oai-sports": ("スポーツデータ", "Sports data"),
    "oai-finance": ("金融データ", "Financial data"),
}


def _url_key(url: Any) -> str:
    """Compare equivalent citations without rewriting the URL a user opens."""
    if not isinstance(url, str) or re.search(r'[\s\x00-\x1f<>"\\]', url):
        return ""
    try:
        parsed = urlsplit(url)
        if parsed.scheme not in {"http", "https"} or not parsed.hostname or parsed.username is not None:
            return ""
        if parsed.port == 0:
            return ""
    except ValueError:
        return ""
    query = "&".join(p for p in parsed.query.split("&") if p.lower() != "utm_source=openai")
    return parsed._replace(netloc=parsed.netloc.lower(), path=parsed.path or "/", query=query).geturl()


def _opened_pages(calls: list[Any]) -> list[str]:
    return [url for call in calls if _read(call, "type") == "web_search_call" and _read(call, "status") == "completed"
            and _read(action := _read(call, "action"), "type") in ("open_page", "find_in_page")
            and _url_key(url := _read(action, "url"))]


def pages_opened(targets: list[str], response: Any) -> bool:
    # Search snippets and model-supplied citations do not establish page access.
    def key(url: str) -> str:
        return _url_key(url).split("#", 1)[0]

    opened = {key(url) for url in _opened_pages(_read(response, "output", []) or [])}
    return all(key(url) in opened for url in targets)


def _deduplicate_source_rows(text: str) -> tuple[str, set[str]]:
    # Keep every inline citation next to its claim. Only remove redundant
    # bibliography rows under a dedicated heading, never body text.
    seen: set[str] = set()
    rows = []
    heading = ""
    in_sources = False
    for row in text.split("\n"):
        if _SOURCE_HEADING.fullmatch(row.strip(" \t\r#*:：")):
            heading = row
            in_sources = True
            continue
        if in_sources and not row.strip():
            continue
        urls = _SOURCE_URL.findall(row)
        keys = {_url_key(url.rstrip(").,;）")) for url in urls} - {""}
        if in_sources:
            source_row = len(urls) == 1 and row.rstrip(" \t\r）。").endswith(urls[0].rstrip("）"))
            if source_row and keys and keys <= seen:
                continue
            if heading:
                rows.append(heading)
                heading = ""
            if not source_row:
                in_sources = False
        rows.append(row)
        seen.update(keys)
    return "\n".join(rows).rstrip(), seen


def _search_references(response: Any) -> tuple[list[Any], list[Any], list[Any]]:
    completed = [
        item for item in _read(response, "output", []) or []
        if _read(item, "type") == "web_search_call" and _read(item, "status") == "completed"
    ]
    citations = [
        annotation for message in final_messages(response)
        for content in _read(message, "content", []) or []
        for annotation in _read(content, "annotations", []) or []
        if _read(annotation, "type") == "url_citation" and _url_key(_read(annotation, "url"))
    ]
    candidates = citations or _opened_pages(completed) + [
        source for call in completed for source in _read(_read(call, "action"), "sources", []) or []
    ]
    return completed, citations, candidates


def unverified_daily_search(question: str, response: Any, language_code: str, *, required: bool) -> str:
    """An attempted search needs a source even when the model chose the tool."""
    topics = daily_topics(question)
    if not topics:
        return ""
    if not required and not any(_read(item, "type") == "web_search_call" for item in _read(response, "output", []) or []):
        return ""  # A clarification before searching is a valid answer.
    completed, _, candidates = _search_references(response)
    if completed:
        for source in candidates:
            url = source if isinstance(source, str) else _read(source, "url")
            if _url_key(url) or (topics == ("weather",) and "oai-weather" in (url, _read(source, "type"))):
                return ""
    return ("I couldn't verify a source for the current information. Please share a dated result."
            if language_code == "en" else "今回の検索では出典を確認できませんでした。日付の分かる資料があれば内容を確認できます。")


def append_response_citations(text: str, response: Any, language_code: str = "ja") -> str:
    """Annotations cite the answer. Search sources only describe what was consulted."""
    completed, citations, candidates = _search_references(response)
    if not completed and not citations:
        return text

    text, seen = _deduplicate_source_rows(text)
    en = language_code == "en"
    links, feeds = [], []
    returned_source = False
    for source in candidates:
        url = source if isinstance(source, str) else _read(source, "url")
        feed = url if isinstance(url, str) and url in _FEEDS else _read(source, "type")
        if isinstance(feed, str) and feed in _FEEDS:
            returned_source = True
            if feed not in seen:
                feeds.append(f"{_FEEDS[feed][int(en)]} ({feed})")
                seen.add(feed)
            continue
        key = _url_key(url)
        if not key:
            continue
        returned_source = True
        if key in seen:
            continue
        seen.add(key)
        title = str(_read(source, "title") or urlsplit(url).netloc).replace("\n", " ").replace("\r", " ")
        title = title.replace("[", "(").replace("]", ")")
        safe_url = url.replace("(", "%28").replace(")", "%29")
        links.append(f"[{title}]({safe_url})")
    if not links and not feeds:
        if returned_source:
            return text
        notice = "No sources were returned for this search." if en else "検索サービスから参照先が返りませんでした。"
        return text + "\n\n" + notice

    heading = "Sources" if en else "出典"
    if not citations:
        heading = "Sources consulted during search" if en else "参照先（検索で参照）"
        links = (feeds + links)[:4]
    return text + "\n\n" + heading + "\n" + "\n\n".join(links)
