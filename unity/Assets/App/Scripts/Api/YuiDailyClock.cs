using System;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace YuiPhysicalAI.Api
{
    /// <summary>Answers complete Japanese date/time questions from a web clock in JST.</summary>
    public static class YuiDailyClock
    {
        private static readonly Regex Date = new Regex(
            @"^(?:(?:今日|きょう|本日)[はの]?)?(?:日付|年月日|(?:何年何月|何月)?何日)(?:何曜日)?$");
        private static readonly Regex Weekday = new Regex(
            @"^(?:(?:今日|きょう|本日)[はの]?)?(?:何曜日?|曜日)$");
        private static readonly Regex Time = new Regex(
            @"^(?:(?:今|いま|現在)[はの]?)?(?:何時(?:何分)?|なんじ|時刻|日本時間)$|^(?:今|いま|現在)の時間$");

        private static readonly TimeSpan Japan = TimeSpan.FromHours(9);

        public static bool Matches(string message) => Parse(message, out _, out _, out _, out _);

        private static bool Parse(string message, out bool date, out bool year, out bool weekday, out bool time)
        {
            date = year = weekday = time = false;
            if (string.IsNullOrWhiteSpace(message) || message.Length > 120) return false;
            string text;
            try { text = message.Normalize(NormalizationForm.FormKC); }
            catch (ArgumentException) { return false; }
            text = Regex.Replace(text, @"\s+", "").Replace(',', '、').TrimEnd('。', '?', '!');
            text = Regex.Replace(text, @"^(?:ねえ|ねぇ|えっと|あの|すみません|ちょっと)[、。?!]?", "");
            text = Regex.Replace(text, @"[をは]?、?(?:教えて(?:ください|くれる)?|お願い(?:します)?)$", "");
            text = Regex.Replace(text, @"^(今日|きょう|本日|今|いま|現在)([はの]?)、", "$1$2");

            bool japan = text.Contains("日本時間");
            text = Regex.Replace(text, @"^(?:(?:今|いま|現在)[はの]?)?日本時間(?:では|で|の|は|だと)、?(?=.)", "");
            // Every requested item must be handled. Leave mixed questions to the selected AI.
            foreach (string part in Regex.Split(text, @"と、?|[、・。?!]+|および|及び"))
            {
                var item = Regex.Replace(part, @"(?:ですか|だっけ|かな|は)$", "");
                if (Date.IsMatch(item))
                {
                    date = true;
                    year |= item.Contains("年");
                    weekday |= item.Contains("曜");
                }
                else if (Weekday.IsMatch(item)) weekday = true;
                else if (Time.IsMatch(item) || (item == "時間" && (date || weekday || japan))) time = true;
                else if (Regex.IsMatch(item, @"^(?:(?:今|いま|現在)の?)?日時$")) date = time = true;
                else return false;
            }
            return true;
        }

        public static bool TryAnswer(string message, DateTimeOffset webNow, out string display, out string speech)
        {
            display = speech = null;
            if (webNow == default || !Parse(message, out var date, out var year, out var weekday, out var time)) return false;
            DateTimeOffset now;
            try { now = webNow.ToOffset(Japan); }
            catch (ArgumentOutOfRangeException) { return false; }
            var today = date || weekday ? "今日は" : "";
            if (date) today += now.ToString(year ? "yyyy年M月d日" : "M月d日", CultureInfo.InvariantCulture);
            if (weekday) today += (date ? "、" : "") + "日月火水木金土"[(int)now.DayOfWeek] + "曜日";
            var clock = time ? "今は" + now.ToString(now.Minute == 0 ? "H時" : "H時m分", CultureInfo.InvariantCulture) : "";
            display = speech = today + (time && today.Length > 0 ? "、" : "") + clock + "です。";
            return true;
        }

        private static class Source
        {
            internal static readonly HttpClient Http = new HttpClient(
                new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { MaxResponseContentBufferSize = 4096 };
            internal static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
            internal static Stopwatch Age;
            internal static DateTimeOffset AtStart;
        }

        // https://utctime.app/api — do not validate the response against the user's wall clock.
        public static DateTimeOffset? ReadUtc(string json, DateTimeOffset? httpDate, TimeSpan? age)
        {
            if (!httpDate.HasValue || age.GetValueOrDefault() != TimeSpan.Zero || string.IsNullOrEmpty(json) || json.Length > 4096)
                return null;
            try
            {
                var data = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (data["unix_ms"]?.Type != JTokenType.Integer || data["unix"]?.Type != JTokenType.Integer) return null;
                var utc = DateTimeOffset.FromUnixTimeMilliseconds((long)data["unix_ms"]);
                if (utc.Year < 2020 || utc.Year > 9998 || utc.ToUnixTimeSeconds() != (long)data["unix"] ||
                    (utc - httpDate.Value).Duration() > TimeSpan.FromSeconds(2)) return null;
                return utc;
            }
            catch (JsonException) { return null; }
            catch (ArgumentException) { return null; }
            catch (OverflowException) { return null; }
        }

        private static async Task<DateTimeOffset?> RefreshAsync(CancellationToken token)
        {
            // A one-use query parameter also protects against caches ignoring no-cache.
            var url = "https://utctime.app/api/now?nocache=" + Guid.NewGuid().ToString("N");
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
                var elapsed = Stopwatch.StartNew();
                using (var response = await Source.Http.SendAsync(request, token).ConfigureAwait(false))
                {
                    if (response.StatusCode != HttpStatusCode.OK ||
                        response.Content?.Headers.ContentType?.MediaType != "application/json") return null;
                    var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var utc = ReadUtc(body, response.Headers.Date, response.Headers.Age);
                    token.ThrowIfCancellationRequested();
                    if (!utc.HasValue) return null;
                    // Estimate the server sample at the midpoint of the round trip.
                    Source.AtStart = utc.Value.ToOffset(Japan).AddTicks(-elapsed.Elapsed.Ticks / 2);
                    Source.Age = elapsed;
                    return Source.AtStart + elapsed.Elapsed;
                }
            }
        }

        public static async Task<DateTimeOffset?> FetchAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                try
                {
                    await Source.Gate.WaitAsync(timeout.Token).ConfigureAwait(false);
                    try
                    {
                        var age = Source.Age?.Elapsed;
                        if (age.HasValue && age.Value < TimeSpan.FromSeconds(30))
                            return Source.AtStart + age.Value;
                        return await RefreshAsync(timeout.Token).ConfigureAwait(false);
                    }
                    finally { Source.Gate.Release(); }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
                catch (HttpRequestException) { token.ThrowIfCancellationRequested(); return null; }
            }
        }
    }
}
