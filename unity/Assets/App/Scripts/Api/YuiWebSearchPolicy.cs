using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using YuiPhysicalAI.LocalAI;
using YuiPhysicalAI.UI;

namespace YuiPhysicalAI.Api
{
    public static class YuiWebSearchPolicy
    {
        internal enum SearchMode { Off, Auto, Required }

        private static readonly string[] NoWeb = {
            "検索しない", "検索せず", "検索は不要", "検索不要", "検索なし", "検索はしない", "検索を使わ",
            "検索しなく", "調べず", "調べないで", "調べなく", "ネットを使わ", "ネットなし",
            "ウェブを使わ", "Webを使わ", "オフラインで", "手元の資料だけ", "添付だけ",
            "検索禁止", "ネット不要", "Web不要", "開かず", "開かないで", "アクセスせず",
            "without searching", "without browsing", "don't search", "do not search", "no web",
            "don't browse", "do not browse", "offline only", "without web", "do not open", "don't open"
        };
        private static readonly string[] Transform = {
            "翻訳", "訳して", "英訳", "和訳", "英語にして", "日本語にして", "言い換え", "校正",
            "添削", "推敲", "リライト", "要約して", "文字起こし", "小説を書", "物語を", "詩を書",
            "作詞", "創作して", "台本を書", "キャッチコピー", "例文を", "絵を描", "ロールプレイ",
            "translate", "rewrite", "proofread", "summarize this", "write a story", "write a poem", "roleplay"
        };
        private static readonly string[] Question = {
            "？", "?", "教えて", "おしえて", "調べ", "検索", "お願い", "知りたい", "案内して",
            "探し", "ほしい", "欲しい", "ください", "あるかな", "いつまで", "いくら", "何時", "どこ",
            "find ", "show me", "look up", "search for", "what ", "where ", "which ", "when ", "how much"
        };
        private static readonly string[] Compare = {
            "リストアップ", "候補", "比較", "一覧", "おすすめ", "オススメ", "お勧め", "ランキング",
            "ピックアップ", "選んで", "いくつか", "比べて", "挙げて", "recommend", "shortlist", "compare", "list "
        };
        private static readonly string[] Product = {
            "買い", "買う", "購入", "商品", "機種", "製品", "型番", "メーカー", "モデル",
            "予算", "円以内", "円以下", "国産", "日本製", "コスパ", "インチ", "テレビ", "イヤホン", "スマホ",
            "パソコン", "buy ", "budget", "models", "made in"
        };
        private static readonly string[] Market = {
            "評判", "口コミ", "クチコミ", "レビュー", "売れ筋", "高評価", "最安", "価格", "在庫",
            "値段", "相場", "発売日", "売ってる", "price", "reviews", "best rated", "top rated", "in stock"
        };
        private static readonly string[] Places = {
            "営業時間", "何時まで", "開店", "閉店", "営業中", "開いてる", "やってる店", "定休日", "近くの", "周辺の",
            "レストラン", "飲食店", "お店", "店舗", "カフェ", "ホテル", "ランチ", "ディナー", "食べログ", "居酒屋", "喫茶店", "Tabelog",
            "opening hours", "open now", "restaurant", "store hours", "near me"
        };
        private static readonly string[] Weather = {
            "天気", "気温", "天候", "予報", "降水", "雨降", "雨が降", "台風", "積雪", "傘いる", "傘は必要",
            "weather", "forecast", "temperature", "will it rain"
        };
        private static readonly string[] Transit = {
            "乗り換え", "乗換", "乗りかえ", "乗り継ぎ", "時刻表", "終電", "始発", "次の電車", "行き方", "行くには",
            "運行", "運休", "遅延", "遅れて", "ダイヤ", "train schedule", "train timetable", "last train",
            "first train", "train delay", "train status"
        };

        private static bool ContainsAny(string message, string[] words)
        {
            foreach (var trigger in words)
                if (message.IndexOf(trigger, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // An empty command is still a command. The sender must reject it locally.
        public static bool TryGetSearchQuery(string message, out string query)
        {
            const string command = "/search";
            query = string.Empty;
            var text = message?.TrimStart();
            if (text == null || !text.StartsWith(command, StringComparison.OrdinalIgnoreCase) ||
                (text.Length > command.Length && !char.IsWhiteSpace(text[command.Length]))) return false;
            query = text.Substring(command.Length).Trim();
            return true;
        }

        public static bool ShouldOffer(string message) => Decide(message) != SearchMode.Off;

        // No local fetches. Screen for credentials, signed links and intranet
        // addresses before offering a search tool. Mirror openai_tools.py.
        private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex UrlToken = new Regex(
            @"(?:[a-z][a-z0-9+.-]{0,15}://|file:/|//(?=[a-z0-9\[])|www\.)(?:(?![と,;]https?://)[^\s<>""「」『』【】、。！？])*", IgnoreCase);
        private static readonly Regex PageIntent = new Regex(
            @"要約|まとめて|内容|読んで|開いて|記事|ページ|サイト|リンク先|調べて|比較|確認して|翻訳|訳して|\b(?:summari[sz]e|read|open|article|page|link|compare|translate|review)\b", IgnoreCase);

        private static string CleanUrl(string token) =>
            Regex.Replace(token.TrimEnd(')', '）', '.', ',', ']', '!', '?', '\''), @"(?:を|の|に|と)(?:要約|まとめ|内容|記事|ページ|翻訳|読んで|開いて|確認|比較|訳して).*$", "");

        private static bool PublicUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "https" && uri.Scheme != "http") || !uri.IsDefaultPort ||
                uri.HostNameType != UriHostNameType.Dns || url.Contains("\\") || uri.UserInfo.Length > 0 ||
                Regex.IsMatch(url, @"^https?://[^/?#]*[@%]", IgnoreCase)) return false;
            var host = uri.IdnHost.TrimEnd('.');
            if (!Regex.IsMatch(host, @"\.[a-z][a-z0-9-]+$", IgnoreCase) ||
                Regex.IsMatch(host, @"\.(?:local|localhost|localdomain|internal|lan|home|arpa|onion|corp|private|ts\.net)$", IgnoreCase))
                return false;
            if (Regex.IsMatch(Uri.UnescapeDataString(uri.AbsolutePath),
                @"://|/(?:reset[\w-]*|auth|oauth|login|invite|share|token|secret|session|private)(?:[/;=]|$)|[a-z0-9]{40,}", IgnoreCase))
                return false;
            return (uri.Fragment.Length == 0 || Regex.IsMatch(uri.Fragment, @"^#[\w.-]{1,40}$")) &&
                (uri.Query.Length == 0 || uri.Query.Substring(1).Split('&').All(p =>
                    Regex.IsMatch(p, @"^(?:id|p|page|v|article|lang|utm_source|utm_medium|utm_campaign)=[a-z0-9._-]{1,36}$", IgnoreCase)));
        }

        public static bool HasRestrictedUrl(string message) =>
            !string.IsNullOrEmpty(message) && UrlToken.Matches(message).Cast<Match>().Any(m => !PublicUrl(CleanUrl(m.Value)));

        internal static void ValidateLookup(string message, string language)
        {
            if (HasRestrictedUrl(message))
                throw new InvalidOperationException(YuiSpeechLanguage.IsEnglish(language)
                    ? "Use a public HTTP(S) link without credentials or private parameters."
                    : "認証情報や非公開のパラメーターを含まない公開用のHTTP(S)リンクを指定してください。");
        }

        internal static string[] PageTargets(string message)
        {
            if (string.IsNullOrEmpty(message) || !UrlToken.IsMatch(message)) return Array.Empty<string>();
            var targets = new List<string>();
            var remaining = UrlToken.Replace(TryGetSearchQuery(message, out var query) ? query : message, m => {
                var url = CleanUrl(m.Value);
                targets.Add(url);
                return m.Value.Substring(url.Length);
            });
            return string.IsNullOrWhiteSpace(remaining) || PageIntent.IsMatch(remaining) ? targets.ToArray() : Array.Empty<string>();
        }

        // A search result, citation, or URL echoed by the model alone is not
        // evidence of opening that document. Keep query values and path case.
        internal static bool PagesOpened(string message, JObject[] calls)
        {
            var targets = PageTargets(message);
            if (targets.Length == 0) return true;
            string Key(string url) => Uri.TryCreate(YuiChatLinkUtility.WithoutTrackingSource(url ?? ""), UriKind.Absolute, out var uri)
                ? uri.GetLeftPart(UriPartial.Query) : "";
            var opened = new HashSet<string>(calls.Where(c => (string)c["status"] == "completed")
                .Select(c => c["action"]).OfType<JObject>()
                .Where(a => (string)a["type"] == "open_page" || (string)a["type"] == "find_in_page")
                .Select(a => Key((string)a["url"])).Where(u => u.Length > 0));
            return targets.All(target => opened.Contains(Key(target)));
        }

        public static bool ShouldRequireTransitSearch(string message) =>
            Decide(message) == SearchMode.Required && IsTransit(message);

        private static bool IsTransit(string message) =>
            ContainsAny(message, Transit) &&
            Regex.IsMatch(message, @"駅|電車|路線|線|新幹線|バス|鉄道|train\b|から.+(?:まで|へ)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Classify only the current turn. Unrecognized requests and follow-ups
        // can use the tool automatically. Never force a search from past notes.
        internal static SearchMode Decide(string message, bool hasImage = false)
        {
            if (string.IsNullOrWhiteSpace(message) || ContainsAny(message, NoWeb) || HasRestrictedUrl(message)) return SearchMode.Off;
            if (TryGetSearchQuery(message, out var query))
                return query.Length == 0 ? SearchMode.Off : SearchMode.Required;
            if (PageTargets(message).Length > 0) return SearchMode.Required;
            var text = message.Trim();
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            if (Regex.IsMatch(text, @"^(?:今日|本日|今週|最新|直近|昨日).{0,24}ニュース(?:を|の)?(?:要約|まとめ)|^summari[sz]e (?:the )?(?:latest|today['’]s) .{0,32}(?:news|headlines)", options))
                return SearchMode.Required;
            if (ContainsAny(text, Transform) && !Regex.IsMatch(text, @"(?:検索し|調べ)(?:てから|た上で)|search (?:the web )?.+ then ", options))
                return SearchMode.Off;

            var compare = ContainsAny(text, Compare);
            var ask = compare || ContainsAny(text, Question) || Regex.IsMatch(text, @"行き方|行くには|ですか|ますか|誰|何円|\bwho\b", options);
            var weather = ContainsAny(text, Weather) || Regex.IsMatch(text, @"(?:今日|明日|今夜|週末).{0,16}[雨雪]");
            var transit = IsTransit(text);
            var market = ContainsAny(text, Market);
            var place = ContainsAny(text, Places);
            var shopping = ContainsAny(text, Product);
            var lookup = Regex.IsMatch(text, @"検索して|調べて|調べたい|探して|search the web|look up|find me", options);

            // No location was supplied in these common short questions. Ask
            // once for the missing information instead of forcing a paid call.
            if (Regex.IsMatch(text, @"^(?:(?:今日|今夜|明日|明後日|週末|今|今週|今晩)(?:の|は)?)?(?:天気|気温|天候|雨降|傘いる|近くの|周辺の|この辺|ここから)|^.{0,18}(?:現在地|最寄り)|\bnear me\b", options))
                return SearchMode.Auto;

            if (Regex.IsMatch(text, @"駅.{0,10}(?:から|発).{1,36}駅") &&
                Regex.IsMatch(text, @"[0-9０-９](?:時|[:：])|始発|終電|乗換|乗り換え|電車で|何分|何時|何線")) return SearchMode.Required;
            var current = @"ニュース|速報|株価|為替|円相場|開催日|イベント|試合結果|最新(?:版|情報)|\b(?:news|latest version|exchange rates?|stock prices?)\b";
            if ((transit && (ask || text.Contains("乗換案内") || text.Contains("乗り換え案内") || text.EndsWith("乗り換え"))) ||
                (ask && (weather || place || market)) || (shopping && compare) ||
                (ask && Regex.IsMatch(text, current + @"|(?:今の|現在の|現職の|current ).{0,40}(?:首相|大統領|総理|知事|社長|CEO|president|prime minister)", options)) ||
                Regex.IsMatch(text, "(?:" + current + @")[はを。!！ 　]*$", options) ||
                Regex.IsMatch(text, @"(?:営業時間|時刻表|運行状況|運行情報|在庫状況|天気予報|の天気)[。!！ 　]*$", options))
                return SearchMode.Required;

            if (lookup) return SearchMode.Auto;
            if (hasImage && !market && !shopping && !place && !weather && !transit) return SearchMode.Off;
            if (Regex.IsMatch(text, @"^(?:こんにちは|こんばんは|おはよう|やっほー|ありがとう|おやすみ|お疲れ様|元気|お元気ですか|ただいま|はじめまして|hello|hi|good morning|thanks|thank you|how are you)[。、！？!?,.\s〜ー]*$", options) ||
                Regex.IsMatch(text, @"自己紹介して|手を振って|表現して|雑談し|慰めて|励まして|(?:書いて|作って|考えて|してみて)(?:ください)?[。！!\s]*$", options) ||
                (!ask && Regex.IsMatch(text, @"(?:疲れた|飲みたい|いい天気|良い天気|失敗した|楽しかった|眠い|嬉しい|だった|だったよ|しちゃった|だね|だよ|だな|なあ|だよね)[ぁあなねよ〜ー。！!\s]*$", options)))
                return SearchMode.Off;

            return SearchMode.Auto;
        }

        public static string AppendCitations(string text, JObject response)
        {
            var items = response.SelectTokens("output[*]").OfType<JObject>().ToArray();
            return AppendCitations(text, items.Where(x => (string)x["type"] == "message").ToArray(),
                items.Where(x => (string)x["type"] == "web_search_call").ToArray(), "ja");
        }

        // Keep the source list in the saved answer; speech is computed before
        // this pass. Only the final message's annotations are claim citations.
        internal static string AppendCitations(string text, JObject[] messages, JObject[] calls, string language) =>
            AppendCitations(text, messages, calls, language, out _);

        internal static string AppendCitations(string text, JObject[] messages, JObject[] calls, string language, out bool providerSource, bool weather = false)
        {
            providerSource = false;
            string Field(JToken value) => value?.Type == JTokenType.String ? (string)value : null;
            var citations = messages.SelectMany(x => x.SelectTokens("content[*].annotations[*]"))
                .OfType<JObject>().Where(x => Field(x["type"]) == "url_citation").ToArray();
            var completed = calls.Where(x => Field(x["status"]) == "completed").ToArray();
            if (citations.Length == 0 && completed.Length == 0) return text;

            var links = new List<YuiChatLink>();
            var positions = new Dictionary<string, int>(StringComparer.Ordinal);
            int Register(string title, string url, bool authoritative)
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                    || (uri.Scheme != "http" && uri.Scheme != "https") || string.IsNullOrEmpty(uri.Host) ||
                    uri.UserInfo.Length > 0 || Regex.IsMatch(url, @"[\s<>\\]")) return 0;
                url = YuiChatLinkUtility.WithoutTrackingSource(url).Replace("(", "%28").Replace(")", "%29");
                if (string.IsNullOrWhiteSpace(title) || title == "Link" || Regex.IsMatch(title, @"(?:https?://|www\.)", RegexOptions.IgnoreCase))
                    title = uri.Host;
                title = Regex.Replace(title, @"[\s\p{Cc}]+", " ").Trim().Replace("[", "(").Replace("]", ")");
                var link = new YuiChatLink(title, url);
                if (positions.TryGetValue(url, out var number))
                {
                    if (!YuiChatLink.IsDomainLike(link.Label) && (authoritative || YuiChatLink.IsDomainLike(links[number-1].Label)))
                        links[number-1] = link;
                    return number;
                }
                links.Add(link);
                positions[url] = links.Count;
                return links.Count;
            }

            var body = YuiChatLinkUtility.NumberSources(text ?? "", (title, url) => Register(title, url, false));
            // The same returned URL can appear both as a citation and an explicit official link.
            body = Regex.Replace(body, @"(\[[1-9][0-9]?\])[ 　]*(?:公式(?:サイト|ページ)?|Official)[：:][ 　]*\1", "$1", RegexOptions.IgnoreCase);
            bool annotated = false;
            foreach (var citation in citations)
                annotated |= Register(Field(citation["title"]), Field(citation["url"]), true) > 0;

            // A search call can list many more pages than the answer cited.
            // Consulted pages are a fallback, never verification of a claim.
            var feeds = new List<string>();
            var directCount = links.Count;
            var fromProvider = annotated;
            if (!annotated)
            {
                foreach (var action in completed.Select(c => c["action"]).OfType<JObject>())
                    if (Field(action["type"]) == "open_page" || Field(action["type"]) == "find_in_page")
                        fromProvider |= Register(null, Field(action["url"]), false) > 0;
                foreach (var item in completed.SelectMany(x => x.SelectTokens("action.sources[*]")))
                {
                    var source = item as JObject;
                    var value = Field(source?["url"]) ?? Field(item) ?? Field(source?["type"]);
                    if (value == "oai-weather" || value == "oai-sports" || value == "oai-finance")
                    {
                        if (!feeds.Contains(value)) feeds.Add(value);
                    }
                    else fromProvider |= Register(Field(source?["title"]), value, false) > 0;
                }
            }
            providerSource = fromProvider || (weather && feeds.Contains("oai-weather"));
            bool en = YuiSpeechLanguage.IsEnglish(language);
            if (links.Count == 0 && feeds.Count == 0)
                return text; // Verification failures are handled by the caller, outside the character's dialogue.

            string Line(YuiChatLink link, int index) => $"[{index + 1}] [{link.Label}]({link.Url})";
            var lines = links.Select(Line).ToList();
            if (!annotated && (links.Count > directCount || feeds.Count > 0))
                lines.Insert(directCount, en ? "Pages consulted during search" : "参照先（検索で参照）");
            lines.AddRange(feeds);
            return body.TrimEnd() + "\n\nSources\n" + string.Join("\n", lines);
        }
    }
}
