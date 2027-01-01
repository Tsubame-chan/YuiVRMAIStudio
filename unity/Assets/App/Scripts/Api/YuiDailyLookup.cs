using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace YuiPhysicalAI.Api
{
    // The same question selects a compact evidence rule for any answering model.
    // No provider, permission, device location or user history is inferred here.
    public static class YuiDailyLookup
    {
        public enum Kind { Other, Weather, Transit, Product, Dining }

        public static Kind Classify(string input)
        {
            if (string.IsNullOrWhiteSpace(input) || input.Length > 1200 ||
                YuiWebSearchPolicy.Decide(input) == YuiWebSearchPolicy.SearchMode.Off) return Kind.Other;
            string s = (YuiWebSearchPolicy.TryGetSearchQuery(input, out var q) ? q : input).ToLowerInvariant();
            if (Regex.IsMatch(s, @"https?://|翻訳|例文|言い換え|書き換え|詩を書|小説|translate|rewrite")) return Kind.Other;
            bool switchService = Regex.IsMatch(s, @"スマホ|携帯|キャリア|格安|sim|通信会社|回線|プロバイダ|機種変");
            if (!switchService && Regex.IsMatch(s, @"乗り[換替か]え|乗換|時刻表|次の電車|終電|始発|駅.{0,24}(?:から|発|出て).{1,38}駅|train (?:time|schedule|route)|by train|public transit")) return Kind.Transit;
            if (Regex.IsMatch(s, @"天気|天候|降水|雨降|雨が降|傘いる|傘は必要|気温|予報|(?:今日|明日|今夜|週末).{0,14}[雨雪]|weather|forecast|will it rain")) return Kind.Weather;
            // Dining budgets must not enter SKU ranking, product speech or the product cache.
            if (Regex.IsMatch(s, @"食べログ|飲食店|レストラン|居酒屋|喫茶店|カフェ(?!ラテ|イン)|ランチ(?!ボックス)|ディナー|ラーメン屋|tabelog|\b(?:restaurants?|cafés?|cafes?|dining)\b") &&
                Regex.IsMatch(s, @"探し|教えて|おすすめ|オススメ|お勧め|調べ|比較|検索|営業|開いて|定休|口コミ|評価|予算|付近|周辺|近く|円以内|選んで|人気|recommend|find|open|near|budget|rated|rating")) return Kind.Dining;
            if (Regex.IsMatch(s, @"在庫|最安|販売価格|値段|価格比較|型番|買いたい|日本製|国産品|最安値|購入候補|売れ筋|in stock|best price|made in") ||
                Regex.IsMatch(s, @"(?:スマホ|格安sim|テレビ|有機el|インチ|機種|製品|商品|モデル|パソコン|イヤホン|円以内|予算|家電|laptop|oled|headphones|phone|models|budget)") &&
                Regex.IsMatch(s, @"価格|円|比較|人気|評判|候補|おすすめ|選んで|レビュー|口コミ|ほしい|欲しい|買う|探して|リスト|buy|recommend|reviews|price|compar")) return Kind.Product;
            return Kind.Other;
        }

        public static string Rule(string question, bool english, bool grounded)
        {
            var kind = Classify(question);
            if (kind == Kind.Other) return "";
            string guidance = kind switch {
                Kind.Weather => english
                    ? "Check area, local date, issue time and units. Separate current observations from forecasts and rain probability by time window."
                    : "地点と現地日付・発表時刻・単位を確認。実況と予報、時間帯別の降水確率を区別。",
                Kind.Transit => english
                    ? "Check both stations, local date and depart-at vs arrive-by. Give lines and transfers. Exact times, platform, fares or disruptions need matching dated evidence."
                    : "発着駅・利用日と出発指定か到着指定かを確認。路線と乗換駅を示す。該当日の根拠がない時刻・番線・運賃・運行情報は未確認とする。",
                Kind.Dining => english
                    ? "For recommendations cross-check several branches, including cafés serving meals unless excluded. For open now start with the latest official holiday or New Year hours by shop (station or mall directories), local time and last orders. Regular hours alone cannot prove it. Intersect with individual pages on the requested site (食べログ = Tabelog): exact branch, score, area, exclusions and meal budget per person. Skip ranges crossing the cap. Return only verified matches in text and speech. Give one concise pick unless asked for more: score, access, price, closing or last order, citations. No unsolicited phone numbers or near misses. If none qualify say so briefly."
                    : "推薦時は食事できるカフェも含め複数店を比較。営業中の条件は駅ビル等の公式店舗別営業表から現地日時・祝日や年末年始の特別営業・ラストオーダーを確認。指定サイト（食べログ等）の個別ページで支店・点数・場所・除外条件・該当時間帯の1人予算を照合。上限をまたぐ店は除く。本文・音声とも全条件を満たす店だけを簡潔に推薦。未確認ならその旨だけ伝え、次点や電話番号は求められた場合のみ。",
                Kind.Product when Regex.IsMatch(question, @"日本の?メーカー|国内メーカー|日本企業|Japanese manufacturers?", RegexOptions.IgnoreCase)
                    && !Regex.IsMatch(question, @"日本製|国内製造|国内生産|国産|made in Japan", RegexOptions.IgnoreCase) => english
                    ? "日本メーカー means the manufacturer is a Japanese company. Verify the company and exact model on official pages. Do not require or infer manufacturing location. Give one short line per model with a single source link. Cite independent reviews separately. No generic introduction."
                    : "日本メーカーは日本企業が条件。製造国の指定はない。企業と型番を公式情報で照合。1機種1行、公式リンクは一度。評判の根拠は別に示す。前置き不要。",
                _ => english
                    ? "Lead with the best match. One short line per SKU. Omit generic buying advice. Match every mandatory constraint per exact SKU. For Japan-made, require explicit manufacturing evidence for that SKU, not brand nationality. Separate manufacturer specs, dated seller price/stock and independent reviews. If none verified, say so."
                    : "適合順に原則1機種1行。定型の注意や結論の繰り返しは省く。型番ごとに必須条件を照合。日本製はその型番の製造国の明記が必要。日本ブランドだけなら未確認。メーカー仕様・販売店の価格と在庫の時点・第三者の評判を分け、完全一致がなければ明記。"
            };
            if (!grounded)
                guidance += english ? " No live evidence. Do not claim to have searched or quote current values." : " 外部の裏付けなし。検索済みと称したり現在値を断定したりしない。";
            return "\n" + guidance;
        }

        // Reorder a single, already-authorized result set. Never add a second
        // query. Retain the original source ordering for equal scores.
        public static IEnumerable<JToken> Rank(JArray results, string query, bool brave)
        {
            if (Classify(query) != Kind.Product) return results;
            var wanted = query.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
            var specs = Regex.Matches(wanted, @"\d{2,3}(?=\s*(?:インチ|型|inch))|有機el|oled|液晶|mini\s*led|[a-z]{1,8}[-_]?[0-9][a-z0-9-]{3,20}")
                .Cast<Match>().Select(m => m.Value).Distinct().Take(6).ToArray();
            bool origin = Regex.IsMatch(wanted, @"日本製|国産|made in japan");
            var rows = results.Take(24).OfType<JObject>().Select((row, i) => {
                string Get(string key) => row[key]?.Type == JTokenType.String ? (string)row[key] : "";
                var raw = Get("title") + " " + Get(brave ? "description" : "content");
                var prefix = raw.Substring(0, Math.Min(1000, raw.Length));
                if (prefix.Length > 0 && char.IsHighSurrogate(prefix[prefix.Length-1])) prefix = prefix.Substring(0, prefix.Length-1);
                var text = prefix.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
                int score = 3 * specs.Count(term => term.All(char.IsDigit)
                    ? Regex.IsMatch(text, @"(?<![0-9])" + term + @"\s*(?:インチ|型|inch)")
                    : term == "oled" || term == "有機el" ? Regex.IsMatch(text, "oled|有機el") : text.Contains(term));
                if (origin && Regex.IsMatch(text, @"日本製(?!ではな|じゃな|でない|以外|を除)|国内生産|原産国|生産国|製造国|made in japan")) score += 4;
                if (Regex.IsMatch(text, @"仕様|公式|仕様表|specifications|製品情報")) score += 2;
                if (Regex.IsMatch(text, @"口コミ|レビュー|評価|reviews?|在庫|税込")) score++;
                var host = Uri.TryCreate(Get("url"), UriKind.Absolute, out var u) ? u.Host : "";
                return new { row, score, host, i };
            }).OrderByDescending(x => x.score).ThenBy(x => x.i);
            var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ordered = rows.ToArray();
            var first = new List<JToken>();
            var repeats = new List<JToken>();
            foreach (var x in ordered)
                (hosts.Add(x.host) ? first : repeats).Add(x.row);
            // A second hit on the same site may be the actual specification page.
            return first.Concat(repeats);
        }
    }
}
