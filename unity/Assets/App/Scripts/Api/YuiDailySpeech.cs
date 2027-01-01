using System;
using System.Text;
using System.Text.RegularExpressions;

namespace YuiPhysicalAI.Api
{
    /// <summary>Reconstruct a spoken summary from saved display text without re-running a lookup.</summary>
    public static class YuiDailySpeech
    {
        private const string Date = @"[0-9]{1,2}月[0-9]{1,2}日";
        private const string Time = @"(?:前日|翌日)?[0-9]{1,2}:[0-9]{2}(?::[0-9]{2})?";
        private static readonly Regex Header = new Regex(
            @"\A(?:(?<day>" + Date + @")[ 　]+)?(?<start>" + Time + @")発 *→ *(?<end>" + Time +
            @")着[ 　]+約?[0-9]+分・乗換(?<changes>[0-9]{1,2})回(?:\n|$)");
        private static readonly Regex Train = new Regex(
            @"(?m)^(?<time>" + Time + @") +(?<from>[^\n→]{1,64}?) +→ +" + Time +
            @" +(?<to>[^\n]{1,64})$(?:\n　(?<line>[^・\n]{1,64})(?:・[^\n]*)?)?");

        // Only for replies with a separate full result in the chat. Keep whole sentences
        // and never shorten an ordinary conversation or a qualifier mid-sentence.
        public static string ProductSummary(string value)
        {
            var text = Regex.Replace(ForReplay(value), @"^(?:検索結果に基づくと|検索結果によると|検索したところ|調べたところ)、\s*", "");
            if (text.Length <= 54) return text;
            int end = text.IndexOfAny(new[] { '。', '！', '？', '\n' });
            return end >= 10 && end <= 72 ? text.Substring(0, end + 1).Trim() : text;
        }

        public static string ForReplay(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var body = text.Replace("\r\n", "\n");
            int footer = body.LastIndexOf("\n\nSources\n", StringComparison.Ordinal);
            if (footer >= 0)
            {
                body = body.Substring(0, footer).TrimEnd();
                body = Regex.Replace(body, @"\[[1-9][0-9]?\](?!\()", "");
            }
            body = Regex.Replace(body, @"(?:\A|\n\n)(?:検索結果に参照先が含まれていません。|No sources were provided for this search\.)\s*\z", "");
            var header = Header.Match(body);
            if (header.Success) return Timetable(body, header);

            // Do not present a relative day from an archived bulletin as today's forecast.
            return Forecast(body, false);
        }

        public static string Forecast(string body, bool live)
        {
            var lines = body.Split('\n');
            if (lines.Length < 3 || !lines[2].StartsWith("降水確率", StringComparison.Ordinal) ||
                !Regex.IsMatch(lines[0], Date + @"（(?:今日|明日|明後日)）$")) return body;
            var day = live ? Regex.Match(lines[0], "明後日|明日|今日").Value : Regex.Match(lines[0], Date).Value;
            var zone = lines[1].Split(new[] { '　' }, 2);
            bool hasZone = zone.Length == 2 && YuiJapanForecast.IsZoneName(zone[0]);
            var place = hasZone ? zone[0] : lines[0].Split('　')[0].Split('（')[0];
            var weather = Regex.Replace(hasZone ? zone[1] : lines[1], @"[ 　]+", "").TrimEnd('。');
            weather = Regex.Replace(weather, @"(?<=時以降)(?!、)|(?<=[^、])(?=所により)", "、");
            // Summarize the first named area only. The chat retains all zones and gaps.
            if (place == "この地域の予報") place = "この地域";
            var chances = Regex.Matches(lines[2], @"(?<chance>[0-9]{1,3})%");
            int high = 0;
            foreach (Match m in chances) high = Math.Max(high, int.Parse(m.Groups["chance"].Value));
            var rain = chances.Count == 0 || lines[2].Contains("未確認") || high > 100
                ? "" : "降水確率は" + (chances.Count > 1 && high > 0 ? "最大" : "") + high + "%です。";
            return day + "の" + place + "は" + weather + "。" + rain;
        }

        private static string Timetable(string body, Match header)
        {
            var oldDay = Regex.Match(body, @"\n[0-9]{4}年(?<day>" + Date + @")の予定（日本時間）");
            string day = oldDay.Success ? oldDay.Groups["day"].Value : header.Groups["day"].Value;
            var speech = new StringBuilder(day.Length == 0 ? "" : day + "、");
            var legs = Train.Matches(body);
            if (legs.Count == 0 || legs.Count != 1 + int.Parse(header.Groups["changes"].Value))
                return speech.Append(header.Groups["start"].Value + "発、" + header.Groups["end"].Value + "に着きます。").ToString();

            var first = legs[0];
            var last = legs[legs.Count - 1];
            if (first.Groups["time"].Value != header.Groups["start"].Value)
                speech.Append(header.Groups["start"].Value + "に徒歩で出発し、");
            speech.Append(first.Groups["from"].Value + "から" + first.Groups["time"].Value + "に出発。");
            for (int i = 1; i < legs.Count; ++i)
            {
                string previous = legs[i - 1].Groups["to"].Value, next = legs[i].Groups["from"].Value;
                if (previous != next) speech.Append(previous + "から" + next + "まで歩き、");
                speech.Append(next + "で乗り換え、");
            }
            string destination = last.Groups["to"].Value;
            if (body.IndexOf("徒歩", last.Index + last.Length, StringComparison.Ordinal) >= 0)
            {
                var walk = Regex.Match(body.Substring(last.Index + last.Length), @"\n[^\n]+ → (?<end>[^\n]+?)[ 　]+徒歩");
                if (walk.Success) destination = walk.Groups["end"].Value;
                speech.Append(last.Groups["to"].Value + "で降りて歩き、");
            }
            return speech.Append(destination + "には" + header.Groups["end"].Value + "に着きます。").ToString();
        }
    }
}
