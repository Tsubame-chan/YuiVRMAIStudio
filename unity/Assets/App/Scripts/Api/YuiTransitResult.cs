using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace YuiPhysicalAI.Api
{
    // Only verified timetable fields reach the chat and TTS. No LLM, fare or raw API messages.
    public sealed class YuiTransitResult
    {
        public string Text, Speech;
        public bool UsesOdpt { get; private set; }
        internal YuiTransitResult Copy() => (YuiTransitResult)MemberwiseClone();
        public DateTimeOffset Departure, Arrival;

        static readonly TimeSpan Japan = TimeSpan.FromHours(9);
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static readonly Regex SafeName = new Regex(@"\A[\p{L}\p{Nd}々・ー 　（）()〜～／＆&＋+‐－-]{1,64}\z");

        public static YuiTransitResult[] Parse(string json, string fromId, string toId, DateTimeOffset whenJst, bool arriveBy)
        {
            var empty = Array.Empty<YuiTransitResult>();
            if (string.IsNullOrWhiteSpace(json) || json.Length > 512 * 1024 ||
                string.IsNullOrWhiteSpace(fromId) || string.IsNullOrWhiteSpace(toId) || fromId == toId) return empty;

            JObject root;
            try
            {
                root = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                whenJst = whenJst.ToOffset(Japan);
            }
            catch (JsonException) { return empty; }
            catch (ArgumentOutOfRangeException) { return empty; }

            if (whenJst.Year == 1 || whenJst.Year == 9999) return empty;
            var day = new DateTimeOffset(whenJst.Date, Japan);
            if (Str(root["date"]) != day.ToString("yyyyMMdd", Invariant) || Str(root["timezone"]) != "Asia/Tokyo" ||
                Str(root["type"]) != (arriveBy ? "arrival" : "departure") ||
                !(root["from"] is JObject from) || Str(from["id"]) != fromId ||
                !(root["to"] is JObject to) || Str(to["id"]) != toId ||
                !(root["journeys"] is JArray journeys)) return empty;

            var results = new List<YuiTransitResult>();
            var seen = new HashSet<string>();
            foreach (var journey in journeys.OfType<JObject>())
            {
                var legs = ReadLegs(journey, from, to);
                if (legs == null) continue;
                var start = day.AddSeconds(legs[0].Start);
                var end = day.AddSeconds(legs[legs.Count - 1].End);
                if (arriveBy ? end > whenJst : start < whenJst) continue;
                var result = Format(legs, start, end);
                result.UsesOdpt = legs.Any(l => l.Odpt);
                if (seen.Add(result.Text)) results.Add(result);
            }
            return (arriveBy ? results.OrderByDescending(x => x.Departure) : results.OrderBy(x => x.Arrival)).ToArray();
        }

        sealed class Leg
        {
            public int Start, End;
            public bool Odpt;
            public string From, To, Line, TrainType, Destination;
            public bool Walk => Line == null;
        }

        static List<Leg> ReadLegs(JObject journey, JObject from, JObject to)
        {
            if (!(journey["legs"] is JArray parts) || parts.Count == 0 || parts.Count > 24 ||
                !Integer(journey["departureSecs"], out int start) || !Integer(journey["arrivalSecs"], out int end) ||
                start < -86400 || end >= 172800 || end <= start || end - start > 86400 ||
                !Integer(journey["durationSecs"], out int duration) || duration != end - start ||
                !Integer(journey["transferCount"], out int transfers)) return null;

            var legs = new List<Leg>();
            int last = start, trains = 0;
            foreach (var part in parts)
            {
                if (!(part is JObject obj) || !(obj["from"] is JObject a) || !(obj["to"] is JObject b) ||
                    !SameStop(from, a) || string.IsNullOrWhiteSpace(Str(b["id"])) ||
                    !Name(a["name"]) || !Name(b["name"]) ||
                    !Integer(obj["departureSecs"], out int dep) || !Integer(obj["arrivalSecs"], out int arr) ||
                    dep < last || (legs.Count == 0 && dep != start) || arr < dep || arr > end) return null;

                var leg = new Leg { Start = dep, End = arr, From = Str(a["name"]), To = Str(b["name"]) };
                switch (Str(obj["kind"]))
                {
                    case "transit":
                        if (Str(obj["mode"]) != "rail" || obj["headwayBased"]?.Type != JTokenType.Boolean ||
                            obj["headwayBased"].Value<bool>() || string.IsNullOrWhiteSpace(Str(obj["tripId"])) ||
                            !Name(obj["routeName"]) || arr == dep || Str(a["id"]) == Str(b["id"])) return null;
                        if (!OptionalName(obj["headsign"]) || !OptionalName(obj["trainType"])) return null;
                        leg.Odpt = Str(a["id"]).StartsWith("odpt-", StringComparison.Ordinal)
                            || Str(b["id"]).StartsWith("odpt-", StringComparison.Ordinal);
                        leg.Line = Str(obj["routeName"]);
                        leg.TrainType = Str(obj["trainType"]);
                        leg.Destination = Str(obj["headsign"]);
                        trains++;
                        break;
                    case "walk":
                        break;
                    default:
                        return null;
                }
                legs.Add(leg);
                last = arr;
                from = b;
            }
            return trains > 0 && trains - 1 == transfers && last == end && SameStop(from, to) ? legs : null;
        }

        static string Str(JToken value) => value?.Type == JTokenType.String ? value.Value<string>() : null;
        static bool Name(JToken value) => !string.IsNullOrWhiteSpace(Str(value)) && SafeName.IsMatch(Str(value));
        static bool OptionalName(JToken value) => value == null || value.Type == JTokenType.Null || Str(value) == "" || Name(value);
        static bool SameStop(JObject a, JObject b) => Str(a["id"]) == Str(b["id"]) && Str(a["name"]) == Str(b["name"]);

        static bool Integer(JToken value, out int number)
        {
            number = 0;
            return value?.Type == JTokenType.Integer && int.TryParse(value.ToString(), NumberStyles.Integer, Invariant, out number);
        }

        // Seconds are relative to the requested service day. Both negative and 24:xx values are possible.
        static string Clock(int seconds, bool speak = false)
        {
            string prefix = seconds < 0 ? "前日" : seconds >= 86400 ? "翌日" : "";
            int time = (seconds + 86400) % 86400;
            int h = time / 3600, m = time / 60 % 60, s = time % 60;
            if (speak) return prefix + h + "時" + (m == 0 ? "" : m + "分") + (s == 0 ? "" : s + "秒");
            return prefix + $"{h:00}:{m:00}" + (s == 0 ? "" : $":{s:00}");
        }

        static string Span(int seconds) => seconds % 60 == 0 ? seconds / 60 + "分" : "約" + ((seconds + 59) / 60) + "分";

        static YuiTransitResult Format(List<Leg> legs, DateTimeOffset start, DateTimeOffset end)
        {
            var first = legs[0];
            var last = legs[legs.Count - 1];
            int changes = legs.Count(x => !x.Walk) - 1;
            var text = new StringBuilder($"{Clock(first.Start)}発 → {Clock(last.End)}着　{Span(last.End - first.Start)}・乗換{changes}回");
            var speech = new StringBuilder();
            Leg previousTrain = null;
            bool walk = false;
            foreach (var leg in legs)
            {
                if (leg.Walk)
                {
                    walk = true;
                    if (leg == first || leg == last || leg.From != leg.To)
                    {
                        string path = leg.From == leg.To ? leg.From + "駅内" : leg.From + " → " + leg.To;
                        text.Append($"\n{path}　徒歩{Span(leg.End - leg.Start)}");
                    }
                    continue;
                }

                string train = leg.Line + (string.IsNullOrEmpty(leg.TrainType) ? "" : "・" + leg.TrainType);
                if (previousTrain == null)
                {
                    if (walk) speech.Append($"{Clock(first.Start, true)}に徒歩で出発し、");
                    speech.Append($"{leg.From}から{Clock(leg.Start, true)}に出発。");
                }
                else
                {
                    // Count walking and waiting together, from the previous train's arrival to this departure.
                    text.Append($"\n乗換 {Span(leg.Start - previousTrain.End)}" + (walk ? "（徒歩を含む）" : ""));
                    if (previousTrain.To != leg.From) speech.Append($"{previousTrain.To}から{leg.From}まで歩き、");
                    speech.Append($"{leg.From}で乗り換え、");
                }
                string direction = string.IsNullOrEmpty(leg.Destination) ? "" : "・" + leg.Destination;
                text.Append($"\n{Clock(leg.Start)} {leg.From} → {Clock(leg.End)} {leg.To}\n　{train}{direction}");
                previousTrain = leg;
                walk = false;
            }
            if (last.Walk) speech.Append($"{previousTrain.To}で降りて徒歩で移動し、");
            speech.Append($"{last.To}には{Clock(last.End, true)}に着きます。");
            return new YuiTransitResult { Departure = start, Arrival = end, Text = text.ToString(), Speech = speech.ToString() };
        }
    }
}
