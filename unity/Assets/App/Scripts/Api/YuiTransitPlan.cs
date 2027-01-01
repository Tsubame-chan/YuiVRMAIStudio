using System;
using System.Text;
using System.Text.RegularExpressions;

namespace YuiPhysicalAI.Api
{
    /// <summary>Local station and time candidates. No itinerary is confirmed here.</summary>
    public sealed class YuiTransitPlan
    {
        public string Url { get; }
        public string Summary { get; }
        public string LinkLabel { get; }
        public string Origin { get; }
        public string Destination { get; }
        public DateTimeOffset WhenJst { get; }
        public bool ArriveBy { get; }
        public bool DepartureOrArrivalUnspecified { get; }
        public bool DateOmitted { get; }
        private readonly bool timeOmitted;
        /// <summary>Require a per-request check even if the provider has already been allowed.</summary>
        public bool RequiresReview { get; }

        private YuiTransitPlan(string origin, string destination, string date, string time, string role,
            bool mentionsLine, DateTimeOffset whenJst, bool requiresReview)
        {
            // Only the two station names are needed for a transit provider.
            Origin = origin.Substring(0, origin.IndexOf('駅'));
            Destination = destination.Substring(0, destination.IndexOf('駅'));
            WhenJst = whenJst;
            ArriveBy = role == "着希望";
            DepartureOrArrivalUnspecified = time != null && role == null;
            DateOmitted = date == null;
            timeOmitted = time == null;
            RequiresReview = requiresReview || DepartureOrArrivalUnspecified;

            // Maps URLs do not document a departure/arrival time parameter.
            Url = "https://www.google.com/maps/dir/?api=1&origin=" + Uri.EscapeDataString(origin)
                + "&destination=" + Uri.EscapeDataString(destination) + "&travelmode=transit";
            Summary = origin + " → " + destination + "｜" + (date ?? "日付未指定") + "・"
                + (time == null ? "時刻未指定" : time + (role ?? "（発着未指定）"))
                + (mentionsLine ? "・路線は要確認" : "");
            LinkLabel = date == null && time == null
                ? "Google マップで確認（日時を指定）" : "Google マップで確認（日時は再指定）";
        }

        // Keep the grammar intentionally narrow. Never pass free text, a profile
        // location, a link supplied by a model, or a guessed current location.
        private static readonly Regex Unsupported = new Regex(
            @"自宅|職場|会社|我が家|現在地|最寄|近くの|自分の|私の|家から|家まで|ここから|どこ|どの駅|この駅|その駅|あの駅|何駅|道の駅|" +
            @"経由|立ち寄|寄って|を通って|途中下車|往復|または|もしくは|あるいは|それとも|どちら|違って|ではなく|じゃなく|以外|" +
            @"徒歩|歩い|歩く|タクシー|自転車|バイク|(?<!電)車で|ドライブ|バスだけ|バスのみ|高速バス|空港まで|" +
            @"天気|気温|ホテル|グルメ|カフェ|飲食店|お店|宿泊|で降りて|行った|行きました|待ち合わせ|" +
            @"翻訳|訳して|例文|英語|リライト|小説|要約|検索しない|検索不要|検索せず|オフライン|" +
            @"昨日|来週|今週|再来週|週末|[月火水木金土日]曜|今夜|今朝|今晩|来月|翌日|終電|始発|最終電車|深夜|正午|[0-9]+分後");

        private static readonly Regex DateToken = new Regex(
            @"明後日|明日|今日|あさって|あした|きょう|" +
            @"(?<![0-9])(?:(?<year>[0-9]{4})年)?(?<month>[0-9]{1,2})月(?<day>[0-9]{1,2})日|" +
            @"(?<![0-9/-])(?:(?<year>[0-9]{4})/)?(?<month>[0-9]{1,2})/(?<day>[0-9]{1,2})(?![0-9/])|" +
            @"(?<![0-9-])(?<year>[0-9]{4})-(?<month>[0-9]{1,2})-(?<day>[0-9]{1,2})(?![0-9-])");
        private static readonly Regex TimeToken = new Regex(
            @"(?<![0-9:])(?<period>午前|午後)?(?<hour>[0-9]{1,2})(?:時(?:(?<half>半)|(?<minute>[0-9]{1,2})分)?|:(?<minute>[0-9]{2}))(?![0-9:])");

        // Date and time tokens become reserved markers before matching the two
        // stations. They can never be captured by a station or region group.
        private const string When = @"(?:[①②](?:ごろ|頃)?(?:までに|に|の|は|発|着|出発|到着)?[、,]?)?";
        private const string Name = @"[一-龯々ヶヵァ-ヺーぁ-ゖ]{1,18}";
        private static readonly Regex Station = new Regex(
            "^" + When + When + @"(?:(?<area>" + Name + @"[都道府県市区町村])にある)?(?<name>(?:JR)?" + Name + ")$");
        private static readonly Regex Separator = new Regex(
            @"^(?:を(?:②に?)?出(?:発(?:して|し|する)?|て|る)|から|より|→|発|出発(?:して|し)?)[、,]?(?:そこから)?(?:電車で)?");
        private static readonly Regex DestinationSuffix = new Regex(
            @"^(?:$|まで|着|到着|へ|行き|に(?!ある|近い|いる|いた)|[①②]|の(?:行き方|乗り?換え?|経路|ルート|電車)|[、,。?](?:$|.*(?:①|②|向か|行き|乗り?換|電車|ルート|経路)))");
        private static readonly Regex ExtraWords = new Regex(
            @"私|僕|自宅|秘密|住所|連絡先|番地|案内|調べ|時間|乗換|乗り換|お願い|方面|付近|周辺|から|行き|です|ます|って|そこ|経路|検索|出発|到着|まで|" +
            @"[一-龯ァ-ヺ](?:の|から|か|と|を|で|に|へ|は)[一-龯ァ-ヺ]");

        // Without two explicit 駅 markers, only accept compact names and an
        // unambiguous boundary. No prose or region qualifier in either field.
        private const string ShortName = @"(?:JR)?(?:(?!駅)[一-龯々ヶヵァ-ヺー]){1,12}";
        private static readonly Regex ShortRoute = new Regex(
            "^(?<when>" + When + When + ")(?<from>" + ShortName + @")(?:の?駅)?(?<via>から|→)(?<to>" +
            ShortName + @")(?:の?駅)?(?<tail>まで.*|へ.*|に.*|の(?:乗り?換|経路|行き方|電車|ルート).*|[①②、,。?!].*|)$");
        private static readonly Regex TransitWords = new Regex(
            @"乗り?換|乗り?継|電車|行き方|行きたい|行く|向か|経路|ルート|出発|到着|着きたい|②(?:発|着)");
        private static readonly Regex DurationQuestion = new Regex(
            @"^(?:まで|へ|に)(?:の|って)?[、,]?(?:電車で)?(?:何分|何時間|ど[のれ][くぐ]らい|所要時間)" +
            @"(?:[くぐ]らい|ほど)?(?:かかる|かかります|掛かる|掛かります|で着く|で行ける|を教えて|は)?" +
            @"(?:の|か|ん?ですか|かな|でしょうか|ください)?[。?!]*$");
        private static readonly Regex RailCue = new Regex(@"電車で|乗り?換え?|乗り?継ぎ");
        private static readonly Regex SimpleRailRequest = new Regex(
            "^(?:まで|へ|に)?(?:の)?" + When + When +
            @"(?:乗り?換え?(?:の)?案内|乗り?継ぎ案内|電車|行き方|経路|ルート)(?:を)?(?:教えて(?:ください)?|お願い(?:します)?)?$");
        private static readonly Regex NonStation = new Regex(
            @"^[一二三四五六七八九十]{1,3}(?:月|日|年)$|" +
            @"開始|終了|最初|最後|前半|後半|開演|終演|開場|閉場|出勤|退勤|出社|退社|始業|終業|起床|就寝|入学|卒業|入社|退職|" +
            @"注文|発送|配達|申請|承認|予約|作業|完了|納品|契約|実家|勤務先|通勤先|友人宅|病室|自室|名前|氏名|機密|個人情報|暗証|口座|パスワード|" +
            @"^(?:今年|今月|今学期|平日|休日|祝日|午前中|朝方|春休み|夏休み|冬休み|学校|病院|仕事|会議|受付|実習|授業|休憩|朝食|昼食|夕食|自分|相手|友達|恋人|家族)$");
        private static readonly Regex UnsupportedRequest = new Regex(
            @"バス|飛行機|自動車|を通|運賃|料金|いくら|距離|何キロ|遅延|運休|乗り?換え?(?:なし|無し)|直通|新幹線(?:だけ|のみ)|" +
            @"おととい|来年|去年|先週|先月|明々?①|前日|日後|今度|夕方|お昼|(?:朝|夜)(?:の|一|②)|(?:[①②]|何分|何時間)(?:前|後)|②(?:間|過ぎ|すぎ|より|[〜~])|" +
            @"したくな|行きたくな|ないで|なくていい|行かない|やめて|せず|やめた|思い出|だった");

        public static bool TryResolve(string query, out YuiTransitPlan plan)
            => TryResolveCore(query, null, out plan);

        /// <summary>Build a candidate for confirmation using Japan's local calendar.</summary>
        public static bool TryResolveRequest(string query, DateTimeOffset now, out YuiTransitPlan plan)
            => TryResolveCore(query, now, out plan);

        internal bool TryReschedule(string change, DateTimeOffset now, bool selectedArrival, out YuiTransitPlan plan)
        {
            plan = null;
            string text;
            try { text = change.Normalize(NormalizationForm.FormKC); }
            catch (ArgumentException) { return false; }
            var date = DateToken.Match(text);
            var time = TimeToken.Match(text);
            string pattern = TimeToken.Replace(DateToken.Replace(text, "①"), "②");
            var m = Regex.Match(pattern, @"^(?:①[のはも、,]?)?(?:(?<role>出発|到着)(?:時刻|時間)?(?:は|を|に)?②?|(?:②(?:までに|に)?)?(?<role>出発|到着|発|着|着きたい)|②(?<role>までに)?)?(?:指定)?(?:に変更(?:して)?|にして|でお願い|で|なら|だと|は|にしてほしい|の場合|お願い)?(?:ください|します|どうなる|どう|ですか|かな)?$");
            if (!m.Success) return false;
            string role = m.Groups["role"].Value;
            if (!date.Success && !time.Success && (role.Length < 2 || timeOmitted)) return false;
            // Resolve only the validated station names. Reuse the original date
            // across midnight and the user's answer to the departure/arrival dialog.
            bool arriveBy = role.Length == 0 ? selectedArrival : role.Contains("着") || role == "までに";
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            var day = date.Success ? date.Value : WhenJst.ToString("yyyy年M月d日", invariant);
            var clock = time.Success ? time.Value : WhenJst.ToString("HH:mm", invariant);
            string side = role.Length == 0 && timeOmitted ? "" : arriveBy ? "着" : "発";
            return TryResolveRequest($"{day}{clock}{side}、{Origin}駅から{Destination}駅まで", now, out plan);
        }

        private static bool TryResolveCore(string query, DateTimeOffset? now, out YuiTransitPlan plan)
        {
            plan = null;
            if (string.IsNullOrWhiteSpace(query) || query.Length > 384 || (!now.HasValue && !query.Contains("駅"))) return false;
            string text;
            try { text = query.Normalize(NormalizationForm.FormKC).Trim(); }
            catch (ArgumentException) { return false; }
            if (text.StartsWith("/search ", StringComparison.OrdinalIgnoreCase))
            {
                if (now.HasValue) return false;
                text = text.Substring(8);
            }
            text = Regex.Replace(text, @"\s+", "");
            if (Unsupported.IsMatch(text) || Regex.IsMatch(text, @"[^一-龯々ヶヵァ-ヺーぁ-ゖ0-9JR、。,.!?:/→\-]"))
                return false;
            if (now.HasValue)
            {
                text = Regex.Replace(text, @"^(?:すみません|すいません|えーと|あのね|あの、|ねえ)[、,。]?", "");
                text = Regex.Replace(text, @"^(?:今から|いまから|これから)[、,]?", "");
                text = Regex.Replace(text, @"^(?:じゃあ|では|それでは|えっと)?[、,]?(?:ちょっと)?調べて(?:ほしい|欲しい)(?:んです|のです)?(?:が|けど)[、,。:]?", "");
            }
            bool transitCue = now.HasValue && (text.Contains("駅") || text.Contains("→") || TransitWords.IsMatch(text));
            bool explicitRail = now.HasValue && (text.IndexOf('駅') != text.LastIndexOf('駅') || RailCue.IsMatch(text));
            text = Regex.Replace(text, @"^(?:乗り?換え?(?:の)?案内|乗り?継ぎ案内|電車で)[、,。:]?", "");

            var dates = DateToken.Matches(text);
            var times = TimeToken.Matches(text);
            if (dates.Count > 1 || times.Count > 1) return false;
            string date = null, time = null;
            int hour = 0, minute = 0;
            if (dates.Count == 1)
            {
                var d = dates[0];
                if (d.Groups["month"].Success)
                {
                    int year = d.Groups["year"].Success ? int.Parse(d.Groups["year"].Value) : 2000;
                    int month = int.Parse(d.Groups["month"].Value), day = int.Parse(d.Groups["day"].Value);
                    if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
                        return false;
                }
                date = d.Value;
                text = DateToken.Replace(text, "①");
            }
            if (times.Count == 1)
            {
                var t = times[0];
                hour = int.Parse(t.Groups["hour"].Value);
                minute = t.Groups["half"].Success ? 30 :
                    t.Groups["minute"].Success ? int.Parse(t.Groups["minute"].Value) : 0;
                if (hour > 23 || minute > 59) return false;
                if (t.Groups["period"].Success)
                {
                    if (hour < 1 || hour > 12) return false;
                    hour = hour % 12 + (t.Groups["period"].Value == "午後" ? 12 : 0);
                }
                time = hour.ToString("00") + ":" + minute.ToString("00");
                text = TimeToken.Replace(text, "②");
            }
            if (Regex.IsMatch(text, @"[0-9:/\-]|午前|午後|[一二三四五六七八九十]時|時半|[①②](?:から|以降|以前|前後)"))
                return false;

            DateTimeOffset whenJst = default;
            if (now.HasValue)
            {
                if (UnsupportedRequest.IsMatch(text) ||
                    !TryWhenJst(now.Value, dates.Count == 0 ? null : dates[0], time != null, hour, minute, out whenJst))
                    return false;
                if (text.IndexOf('駅') == text.LastIndexOf('駅'))
                {
                    var route = ShortRoute.Match(text);
                    if (!route.Success) return false;
                    // Avoid treating arbitrary ranges like 春から夏まで as trips.
                    if (!transitCue && time == null)
                    {
                        var tail = route.Groups["tail"].Value;
                        if (!Regex.IsMatch(route.Groups["from"].Value, @"^[一-龯々ヶヵ]{2,12}$") ||
                            !Regex.IsMatch(route.Groups["to"].Value, @"^[一-龯々ヶヵ]{2,12}$") ||
                            (!Regex.IsMatch(tail, @"^まで[。?!]?$") && !DurationQuestion.IsMatch(tail))) return false;
                    }
                    text = route.Result("${when}${from}駅${via}${to}駅${tail}");
                }
            }

            var parts = text.Split('駅');
            if (parts.Length != 3 || !DestinationSuffix.IsMatch(parts[2])) return false;
            var separator = Separator.Match(parts[1]);
            if (!separator.Success) return false;
            string origin = StationLabel(parts[0]);
            string destination = StationLabel(parts[1].Substring(separator.Length));
            if (origin == null || destination == null || origin == destination) return false;
            bool requiresReview = true;
            if (now.HasValue)
            {
                string from = origin.Substring(0, origin.IndexOf('駅'));
                string to = destination.Substring(0, destination.IndexOf('駅'));
                if (NonStation.IsMatch(from) || NonStation.IsMatch(to) || from == to) return false;
                // A station pair can also occur in unrelated stories or tasks.
                var tail = Regex.Replace(parts[2], @"[、,。?!]", "");
                bool simpleTail = Regex.IsMatch(tail, "^(?:まで|へ|に)?" + When + When + "$") ||
                    DurationQuestion.IsMatch(tail) || SimpleRailRequest.IsMatch(tail);
                if (!simpleTail && !TransitWords.IsMatch(tail)) return false;
                // Stationless ranges and duration questions also occur in everyday
                // speech. Never disclose those labels silently on a standing grant.
                bool clearRequest = explicitRail || Regex.IsMatch(text, @"②(?:出発|到着|発|着)");
                requiresReview = !clearRequest || !simpleTail || text.Contains("線") ||
                    origin.Contains(" ") || destination.Contains(" ") ||
                    !Regex.IsMatch(from, "^" + ShortName + "$") || !Regex.IsMatch(to, "^" + ShortName + "$");
            }

            string role = null;
            if (time != null)
            {
                if (Regex.IsMatch(text, @"②(?:頃|ごろ)?(?:までに|に)?(?:到着|着)|(?:到着|着)は?②")) role = "着希望";
                else if (Regex.IsMatch(text, @"②(?:頃|ごろ)?(?:までに|に)?(?:出発|出て|発)|(?:出発|発)は?②|②[^駅]*駅(?:を出|発)")) role = "発希望";
                else if (text.Contains("②までに")) role = "着希望";
                else if (now.HasValue && Regex.IsMatch(parts[2], @"(?:へ|に|まで)(?:に)?(?:到着|着きたい)")) role = "着希望";
                if (text.Contains("②までに")) time += "までに";
                else if (Regex.IsMatch(text, "②(?:頃|ごろ)")) time += "頃";
            }
            plan = new YuiTransitPlan(origin, destination, date, time, role, text.Contains("線"), whenJst, requiresReview);
            return true;
        }

        private static bool TryWhenJst(DateTimeOffset now, Match date, bool hasTime, int hour, int minute,
            out DateTimeOffset when)
        {
            when = default;
            try
            {
                var jst = now.ToOffset(TimeSpan.FromHours(9));
                var current = new DateTimeOffset(jst.Year, jst.Month, jst.Day, jst.Hour, jst.Minute, 0, jst.Offset);
                if (!hasTime)
                {
                    when = current;
                    return date == null || date.Value == "今日" || date.Value == "きょう";
                }

                var day = jst.Date;
                if (date != null && date.Groups["month"].Success)
                {
                    int month = int.Parse(date.Groups["month"].Value), number = int.Parse(date.Groups["day"].Value);
                    int year = date.Groups["year"].Success ? int.Parse(date.Groups["year"].Value) :
                        jst.Year + (month < jst.Month || (month == jst.Month && number < jst.Day) ? 1 : 0);
                    day = new DateTime(year, month, number);
                }
                else if (date != null)
                {
                    if (date.Value == "明日" || date.Value == "あした") day = day.AddDays(1);
                    if (date.Value == "明後日" || date.Value == "あさって") day = day.AddDays(2);
                }
                when = new DateTimeOffset(day.Year, day.Month, day.Day, hour, minute, 0, jst.Offset);
                if (date == null && when < current) when = when.AddDays(1);
                return when >= current;
            }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        private static string StationLabel(string value)
        {
            // 「大阪の駅」 is a common dictated form of 「大阪駅」.
            if (value.EndsWith("の", StringComparison.Ordinal)) value = value.Substring(0, value.Length - 1);
            var match = Station.Match(value);
            if (!match.Success) return null;
            string name = match.Groups["name"].Value;
            if (ExtraWords.IsMatch(name) || ExtraWords.IsMatch(match.Groups["area"].Value)) return null;
            if (!Regex.IsMatch(name, "[一-龯ァ-ヺ]") || Regex.IsMatch(name, "^(?:仮|謎|最寄り|乗換|次|近所|甲|乙)$")) return null;
            return name + "駅" + (match.Groups["area"].Success ? " " + match.Groups["area"].Value : "");
        }
    }
}
