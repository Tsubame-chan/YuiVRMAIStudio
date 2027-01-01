using System;
using System.Text.RegularExpressions;

namespace YuiPhysicalAI.Api
{
    // One immediately preceding result per conversation. Reading a draft never
    // consumes it. The send consumes it before asking permission or doing I/O.
    public sealed class YuiDailyContext
    {
        private DateTimeOffset saved;
        private string pendingDay;
        private YuiJapanForecast area;
        private YuiTransitPlan route;
        private bool selectedArrival;

        public void Remember(DateTimeOffset now, string awaitingPlace = null, YuiJapanForecast forecast = null,
            YuiTransitPlan trip = null, bool arriveBy = false)
        {
            saved = now;
            pendingDay = awaitingPlace;
            area = forecast;
            route = trip;
            selectedArrival = arriveBy;
        }

        public void Clear() => Remember(default);

        public void RememberTransit(DateTimeOffset now, YuiTransitPlan trip, bool arriveBy, YuiTransitClient.Status status)
        {
            // A route may be unavailable at this hour even though both stations were resolved.
            if (status == YuiTransitClient.Status.Ok || status == YuiTransitClient.Status.NoRoute)
                Remember(now, trip: trip, arriveBy: arriveBy);
            else Clear();
        }

        public YuiDailyQuery Resolve(string input, DateTimeOffset now)
        {
            bool recent = saved != default && now >= saved && now - saved < TimeSpan.FromMinutes(5);
            var q = YuiDailyQuery.Resolve(input, recent ? pendingDay : null, now);
            if (!recent || (area == null && route == null) || string.IsNullOrWhiteSpace(input) ||
                input.Length > 64 || q.Clock || q.DeviceWeatherDay != null || q.Trip != null ||
                q.Forecast != null || YuiWebSearchPolicy.Decide(input) == YuiWebSearchPolicy.SearchMode.Off) return q;

            // Only a short, complete change of conditions. Do not append a
            // previous place or station pair to arbitrary text or a model prompt.
            string text = Regex.Replace(input, @"\s+", "").TrimEnd('。', '？', '?', '！', '!');
            text = Regex.Replace(text, @"^(?:じゃあ?|それじゃあ?|それでは|では|なら|ちなみに|やっぱり)[、,，]?", "");
            if (area != null)
            {
                var m = Regex.Match(text, @"^(?<day>明後日|あさって|明日|あした|あす|今日|きょう)(?:の|は|も)?(?:同じ(?:場所|地域)(?:の|で)?)?(?:お?天気(?:予報)?|降水確率|雨が?降る|傘いる)?(?:は|も|を|って)?(?:どう|教えて|調べて|お願い)?(?:ですか|かな|ください|します)?$");
                if (m.Success || q.AskWeatherDay != null)
                {
                    q.Forecast = area.ForDay(m.Success ? m.Groups["day"].Value : q.AskWeatherDay);
                    q.AskWeatherDay = null;
                    q.Kind = YuiDailyLookup.Kind.Weather;
                }
            }
            else if (route != null && route.TryReschedule(text, now, selectedArrival, out var revised))
            {
                q.Trip = revised;
                q.Kind = YuiDailyLookup.Kind.Transit;
            }
            return q;
        }
    }

    // Shared by the pre-send label and the actual dispatch. Never contacts a provider.
    public sealed class YuiDailyQuery
    {
        public YuiTransitPlan Trip;
        public YuiJapanForecast Forecast;
        public string AskWeatherDay;
        public bool Clock;
        public string DeviceWeatherDay;
        public YuiDailyLookup.Kind Kind;

        public static YuiDailyQuery Resolve(string message, string pendingWeatherDay, DateTimeOffset now)
        {
            var q = new YuiDailyQuery();
            if (string.IsNullOrWhiteSpace(message) || message.Length > 512 || message.TrimStart().StartsWith("/")) return q;

            if (YuiWebSearchPolicy.Decide(message) == YuiWebSearchPolicy.SearchMode.Off) return q;
            if (YuiDailyClock.Matches(message)) { q.Clock = true; return q; }
            // Only an explicit current-place weather request may invoke Core Location.
            var local = Regex.Replace(message, @"[、。！!？?，,\s]", "");
            if (Regex.IsMatch(local, @"^(?:今の|今日の|明日の|明後日の)?(?:(?:現在の)?(?:端末の|デバイスの|スマホの|私の)?(?:現在地|位置情報|今いる場所|ここ|この辺り?)(?:の情報|の位置情報)?(?:を(?:取得|確認|利用)して|を使って|で|の|は)?){1,2}(?:今の|今日の|明日の|明後日の)?(?:お?天気(?:予報)?|降水確率|雨降る|傘いる)(?:を|は|って)?(?:どう|教えて|調べて|知りたい|お願い)?(?:ですか|かな|ください|ほしい|します)?$"))
            {
                q.DeviceWeatherDay = local.Contains("明後日") ? "明後日" : local.Contains("明日") ? "明日" : "今日";
                return q;
            }
            var missing = Regex.Match(message.Trim(), @"^(?<day>明後日|あさって|明日|あした|今日|きょう)?(?:の|は)?(?:お?天気(?:予報)?|降水確率|雨降る|雨が降る|傘いる)(?:は|を|って)?(?:どう|教えて|何パーセント|知りたい|お願い)?(?:ですか|かな|ください|します)?[。？?！!\s]*$");
            if (missing.Success)
            {
                q.AskWeatherDay = missing.Groups["day"].Value;
                return q;
            }
            if (pendingWeatherDay != null && Regex.IsMatch(message, @"^[一-龠々ぁ-んァ-ンー]{1,24}[。！!？?]?$"))
            {
                var place = Regex.Replace(message, @"(?:でお願い(?:します)?|です|で)?[。！!？?]?$", "");
                if (YuiJapanForecast.TryForMunicipality(place, pendingWeatherDay, out q.Forecast) ||
                    YuiJapanForecast.TryResolve(pendingWeatherDay + "の" + place + "の天気", out q.Forecast))
                {
                    q.Kind = YuiDailyLookup.Kind.Weather;
                    return q;
                }
                // Do not forward an unresolved municipality from a location
                // prompt to a language model as an unrelated chat message.
                if (Regex.IsMatch(place, @"^.{1,15}[市区町村]$"))
                {
                    q.AskWeatherDay = pendingWeatherDay;
                    return q;
                }
            }
            if (YuiJapanForecast.TryResolve(message, out q.Forecast)) q.Kind = YuiDailyLookup.Kind.Weather;
            else if (YuiTransitPlan.TryResolveRequest(message, now, out q.Trip)) q.Kind = YuiDailyLookup.Kind.Transit;
            else q.Kind = YuiDailyLookup.Classify(message);
            return q;
        }

        // Never remember free-form or explicitly refreshed research, IDs, contact info or URLs.
        public static bool SimpleProduct(string text) =>
            !string.IsNullOrWhiteSpace(text) && text.Length <= 96 &&
            !Regex.IsMatch(text, @"最新|再検索|調べ直|もう一度|更新|今すぐ|再度|さっき|それ|同じ|前の|自宅|住所|連絡先|電話|名前|メール|アカウント|パスワード|秘密|個人|注文番号|[0-9０-９]{7}|[:：@＠/\\\r\n]") &&
            YuiDailyLookup.Classify(text) == YuiDailyLookup.Kind.Product;
    }
}
