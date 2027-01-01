using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace YuiPhysicalAI.Api
{
    // One confirmed search. Only station names and the selected journey conditions
    // cross this boundary. Never pass the chat request, cookies or model credentials.
    public sealed class YuiTransitClient
    {
        const string Root = "https://api.transit.ls8h.com/api/v1/";
        const int MaxPairs = 4;
        readonly Func<string, CancellationToken, Task<string>> fetch;

        readonly Func<DateTimeOffset> clock;

        // Session memory only. Reading an entry never extends its lifetime.
        readonly YuiLookupCache<string, string[]> stationIds = new YuiLookupCache<string, string[]>(32, 30);
        readonly YuiLookupCache<(string, string, DateTimeOffset, bool), YuiTransitResult> itineraries =
            new YuiLookupCache<(string, string, DateTimeOffset, bool), YuiTransitResult>(8, 2);

        static class Transport
        {
            internal static readonly HttpClient Http = new HttpClient(
                new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { MaxResponseContentBufferSize = 512 * 1024 };
        }

        public YuiTransitClient(Func<string, CancellationToken, Task<string>> get = null, Func<DateTimeOffset> now = null)
        {
            fetch = get ?? GetAsync;
            clock = now ?? (() => DateTimeOffset.UtcNow);
        }

        static async Task<string> GetAsync(string url, CancellationToken token)
        {
            using var response = await Transport.Http.GetAsync(url, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        }

        async Task<string[]> StationsAsync(string name, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var json = await fetch(Root + "locations/suggest?q=" + Uri.EscapeDataString(name) + "&limit=30", token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return YuiTransitStations.Resolve(json, name);
        }

        // Visit different lines at both ends before using the remaining request
        // budget for cross-combinations. Large interchange stations can have many IDs.
        static IEnumerable<(string from, string to)> Pairs(string[] starts, string[] ends)
        {
            int count = 0;
            for (int shift = 0; shift < Math.Min(starts.Length, ends.Length); ++shift)
                for (int i = 0; i < Math.Max(starts.Length, ends.Length); ++i)
                {
                    int a = starts.Length >= ends.Length ? i : (i + shift) % starts.Length;
                    int b = starts.Length >= ends.Length ? (i + shift) % ends.Length : i;
                    if (starts[a] == ends[b]) continue;
                    yield return (starts[a], ends[b]);
                    if (++count == MaxPairs) yield break;
                }
        }

        public enum Status { Ok, OriginUnknown, DestinationUnknown, NoRoute, Unavailable }

        static (string, string, DateTimeOffset, bool) Key(YuiTransitPlan plan, bool arriveBy)
            => (plan.Origin, plan.Destination, plan.WhenJst, arriveBy);

        // A miss here must leave the caller free to ask for network consent.
        public bool TryGetCached(YuiTransitPlan plan, bool arriveBy, out YuiTransitResult route)
        {
            route = null;
            if (plan == null || plan.WhenJst == default) return false;
            route = itineraries.Get(Key(plan, arriveBy), clock())?.Copy();
            return route != null;
        }

        public async Task<(Status status, YuiTransitResult route)> SearchAsync(
            YuiTransitPlan plan, bool arriveBy, CancellationToken token)
        {
            if (plan == null || plan.WhenJst == default) throw new ArgumentException(nameof(plan));
            token.ThrowIfCancellationRequested();
            if (TryGetCached(plan, arriveBy, out var cached)) return (Status.Ok, cached);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
            timer.CancelAfter(TimeSpan.FromSeconds(15));
            var stop = timer.Token;
            var routes = new List<YuiTransitResult>();
            bool unavailable = false;
            var requested = clock();
            var knownStarts = stationIds.Get(plan.Origin, requested);
            var knownEnds = stationIds.Get(plan.Destination, requested);
            string[] starts = knownStarts, ends = knownEnds;
            try
            {
                starts ??= await StationsAsync(plan.Origin, stop).ConfigureAwait(false);
                if (starts.Length == 0) return (Status.OriginUnknown, null);
                ends ??= await StationsAsync(plan.Destination, stop).ConfigureAwait(false);
                if (ends.Length == 0) return (Status.DestinationUnknown, null);
                var query = "&date=" + plan.WhenJst.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
                    + "&time=" + plan.WhenJst.ToString("HH':'mm", CultureInfo.InvariantCulture)
                    + "&type=" + (arriveBy ? "arrival" : "departure") + "&numItineraries=3&allowModes=rail";
                foreach (var pair in Pairs(starts, ends))
                {
                    stop.ThrowIfCancellationRequested();
                    string url = Root + "plan?from=" + Uri.EscapeDataString(pair.from)
                        + "&to=" + Uri.EscapeDataString(pair.to) + query;
                    var data = await fetch(url, stop).ConfigureAwait(false);
                    stop.ThrowIfCancellationRequested();
                    routes.AddRange(YuiTransitResult.Parse(data, pair.from, pair.to, plan.WhenJst, arriveBy));
                }
            }
            catch (HttpRequestException) { unavailable = true; }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { unavailable = true; }
            token.ThrowIfCancellationRequested();
            // Arrival searches may otherwise suggest trains that have already left.
            var now = clock();
            routes.RemoveAll(r => r.Departure < now);
            if (routes.Count == 0) return (unavailable ? Status.Unavailable : Status.NoRoute, null);
            var ordered = arriveBy
                ? routes.OrderByDescending(r => r.Departure).ThenBy(r => r.Arrival)
                : routes.OrderBy(r => r.Arrival).ThenByDescending(r => r.Departure);
            var best = ordered.First();
            token.ThrowIfCancellationRequested();
            // Never retain an interrupted lookup, even if an earlier pair returned a usable train.
            if (!unavailable && !stop.IsCancellationRequested && now >= requested)
            {
                if (knownStarts == null) stationIds.Put(plan.Origin, starts, now);
                if (knownEnds == null) stationIds.Put(plan.Destination, ends, now);
                itineraries.Put(Key(plan, arriveBy), best.Copy(), now, best.Departure);
            }
            return (Status.Ok, best);
        }
    }
}
