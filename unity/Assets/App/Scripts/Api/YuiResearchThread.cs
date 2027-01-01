using System;
using System.Text.RegularExpressions;
using Kind = YuiPhysicalAI.Api.YuiDailyLookup.Kind;

namespace YuiPhysicalAI.Api
{
    // Only the last cited comparison, in memory. Never persist its full text in
    // the short dialogue buffer, or reconstruct missing candidates from it.
    public sealed class YuiResearchThread
    {
        private readonly string character, session, mode, user;
        private readonly DateTimeOffset started;
        internal string Criteria { get; }
        internal string Comparison { get; }
        public Kind Topic { get; }

        private YuiResearchThread(ChatRequest request, string query, Kind topic, DateTimeOffset now, string comparison)
        {
            Criteria = query;
            // Never silently cut the last items from an oversized list.
            Comparison = comparison?.Length > 12000 ? string.Empty : comparison;
            character = request.CharacterId;
            session = request.SessionId;
            mode = request.Mode;
            user = request.UserId;
            Topic = topic;
            started = now;
        }

        // Never carry an explicit command, address, identifier or free-form document into a lookup.
        private static bool Eligible(string text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 240 &&
            !Regex.IsMatch(text, @"自宅|住所|連絡先|電話|名前|メール|アカウント|パスワード|秘密|個人|注文番号|現在地|[0-9０-９]{7}|[:：@＠/\\\r\n]") &&
            YuiWebSearchPolicy.ShouldOffer(text);

        public static YuiResearchThread Begin(ChatRequest request, string query, DateTimeOffset now, string comparison = null)
        {
            if (request.Secret || string.IsNullOrEmpty(request.SessionId) || string.IsNullOrEmpty(request.CharacterId) ||
                !Eligible(query)) return null;
            var topic = YuiDailyLookup.Classify(query);
            return topic == Kind.Product || topic == Kind.Dining ? new YuiResearchThread(request, query, topic, now, comparison) : null;
        }

        private static string Detail(string text)
        {
            var s = Regex.Replace(text, @"[\s、。！!？?，,]", "");
            return Regex.Replace(s, @"^(?:じゃあ?|では|なら|あと|それなら|それと|やっぱり|やっぱ)?(?:その中(?:から|で)?|この中(?:から|で)?|さっきの候補(?:から|で)?|それぞれの?|条件を)?", "");
        }

        internal static bool ReorderOnly(string text) =>
            Regex.IsMatch(Detail(text), @"^(?:(?:価格|値段|料金|評価|点数)(?:が|の)?)?(?:安い順|高い順|安いもの順|安いのは|一番安いのは|表に|一覧に)(?:に|で)?(?:並べ替えて|並べて|して|教えて|お願い)?(?:ください|します)?$");

        public bool Matches(string text, DateTimeOffset now)
        {
            if (now < started || now - started >= TimeSpan.FromMinutes(5) || text?.Length > 80 || !Eligible(text)) return false;
            var s = Detail(text);
            if (ReorderOnly(text)) return true;
            if (Criteria.Length + text.Length + 1 > 240) return false;
            // Accept a short changed condition, never a whole second question on another subject.
            const string suffix = @"(?>なら|がいい|だけ|まで|以内|以下|以上|未満|のもの|のやつ|の店|に変更|にして|に絞って|で絞って|でも|で|は|だと|にしたら|にすると|に|を|の|どう|教えて|探して|お願い|できますか|いける|ください|ほしい|ある|ありますか|します|ですか|かな){0,6}$";
            if (Regex.IsMatch(s, @"^(?:(?:予算|上限|一人|1人)(?:を|は|が|の予算|あたり)?)?[0-9０-９]{1,6}(?:[.．][0-9０-９]{1,2})?万?円" + suffix)) return true;
            if (Topic == Kind.Dining)
                return Regex.IsMatch(s, @"^(?:(?:ラーメン(?:屋(?:さん)?)?|カフェ|居酒屋|和食|洋食|中華|焼肉|イタリアン|寿司)(?:も可|もあり|も含めて|も入れて|は除外|は除く|以外|抜き|を除いて|だけ)|(?:星|評価|点数)[0-5０-５](?:[.．][0-9０-９]{1,2})?点?)" + suffix);
            return Regex.IsMatch(s, @"^(?:(?:設置幅|横幅|本体幅|幅|高さ|奥行き?|重さ|重量|サイズ)(?:が|は|を)?[0-9０-９]{1,4}(?:[.．][0-9０-９]{1,2})?(?:cm|mm|m|センチ(?:メートル)?|ミリ|kg|キロ)|[0-9０-９]{2,3}(?:インチ|型)|(?:日本製|国内製造|日本メーカー|国内メーカー)(?:じゃなくて|ではなく|ではなくて)?(?:日本製|国内製造|日本メーカー|国内メーカー)?(?:でもいい|でいい|限定)?)" + suffix, RegexOptions.IgnoreCase);
        }

        // The original brand-only rule would otherwise contradict a subsequent
        // explicit manufacturing constraint (or the reverse). Never put user text in instructions.
        internal static string EvidenceRule(ChatRequest request)
        {
            var previous = request?.ResearchCriteria;
            if (previous != null && YuiDailyLookup.Classify(previous) == Kind.Product)
            {
                var origin = Regex.Match(previous + "、" + request.Message,
                    @"日本の?メーカー|国内メーカー|日本製|国内製造|国内生産|国産", RegexOptions.RightToLeft);
                if (origin.Success)
                    return origin.Value.EndsWith("メーカー", StringComparison.Ordinal)
                        ? " Verify the Japanese company and exact model on official pages. Do not infer manufacturing location."
                        : " Require explicit evidence of manufacture in Japan for the exact model. Brand nationality alone is insufficient.";
            }
            return YuiDailyLookup.Rule(previous ?? request?.Message, true, true);
        }

        public bool Apply(ChatRequest request, DateTimeOffset now, out string query)
        {
            request.ResearchSource = null;
            query = request.Message;
            if (request.Secret || request.CharacterId != character || request.SessionId != session ||
                request.Mode != mode || request.UserId != user || !Matches(request.Message, now)) return false;
            if (Comparison == string.Empty)
                throw new InvalidOperationException("前の比較が長いため、候補を絞ってください。");
            request.ResearchSource = this;
            if (!ReorderOnly(request.Message)) query = Criteria + "、" + request.Message.Trim();
            return true;
        }
    }
}
