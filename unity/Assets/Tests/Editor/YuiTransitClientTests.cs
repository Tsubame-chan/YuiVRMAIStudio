using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiTransitClientTests
    {
        static readonly DateTimeOffset Day = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(9));
        static YuiTransitPlan Request()
        {
            Assert.True(YuiTransitPlan.TryResolveRequest("すみません、17時45分に茅場町駅から八潮駅までの乗換案内", Day, out var plan));
            return plan;
        }

        static string Stops(string name, params string[] ids) => JsonConvert.SerializeObject(new
        {
            stations = ids.Select(id => new { id, kind = "station", name, lat = 35.6, lon = 139.8 })
        });

        static string Train(string origin, int dep, int arr, bool arrive)
        {
            var from = new { id = origin, name = "茅場町" };
            var to = new { id = "odpt-z:Z", name = "八潮" };
            return JsonConvert.SerializeObject(new
            {
                from, to, date = "20270101", timezone = "Asia/Tokyo", type = arrive ? "arrival" : "departure",
                journeys = new[] { new {
                    departureSecs = dep, arrivalSecs = arr, transferCount = 0, durationSecs = arr-dep,
                    fare = 9999, legs = new[] { new {
                        from, to, kind = "transit", mode = "rail", departureSecs = dep, arrivalSecs = arr,
                        headwayBased = false, tripId = "test", routeName = "試験線"
                    } }
                } }
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task ChoosesAcrossLinesAtSameStationAndSendsNoChat(bool arrive)
        {
            var responses = new Queue<string>(new[] {
                Stops("茅場町", "x:A", "x:B"), Stops("八潮", "odpt-z:Z"),
                Train("x:A", arrive ? 61000 : 63900, arrive ? 63600 : 66200, arrive),
                Train("x:B", arrive ? 62000 : 63960, arrive ? 63800 : 66000, arrive)
            });
            var urls = new List<string>();
            var client = new YuiTransitClient((url, _) => {
                urls.Add(Uri.UnescapeDataString(url));
                return Task.FromResult(responses.Dequeue());
            }, () => Day);
            var answer = await client.SearchAsync(Request(), arrive, CancellationToken.None);
            Assert.AreEqual(YuiTransitClient.Status.Ok, answer.status);
            Assert.AreEqual(Day.AddSeconds(arrive ? 62000 : 63960), answer.route.Departure);
            Assert.True(answer.route.UsesOdpt);
            StringAssert.DoesNotContain("9999", answer.route.Text + answer.route.Speech);
            const string root = "https://api.transit.ls8h.com/api/v1/";
            var parameters = "&to=odpt-z:Z&date=20270101&time=17:45&type=" + (arrive ? "arrival" : "departure") +
                "&numItineraries=3&allowModes=rail";
            CollectionAssert.AreEqual(new[] {
                root+"locations/suggest?q=茅場町&limit=30", root+"locations/suggest?q=八潮&limit=30",
                root+"plan?from=x:A"+parameters, root+"plan?from=x:B"+parameters
            }, urls);
        }

        [Test]
        public async Task ArrivalRequestCannotRecommendDepartedTrain()
        {
            var q = new Queue<string>(new[] { Stops("茅場町", "x:A"), Stops("八潮", "odpt-z:Z"), Train("x:A", 61000, 63000, true) });
            var client = new YuiTransitClient((url, _) => Task.FromResult(q.Dequeue()), () => Day.AddSeconds(61800));
            var answer = await client.SearchAsync(Request(), true, CancellationToken.None);
            Assert.AreEqual(YuiTransitClient.Status.NoRoute, answer.status);
            Assert.Null(answer.route);
        }

        // All cache tests use the injected clock and fake service, including cache misses.
        sealed class Service
        {
            public DateTimeOffset Now = Day;
            public int Calls;
            public YuiTransitClient Client() => new YuiTransitClient(Fetch, () => Now);
            public Task<string> Fetch(string url, CancellationToken _)
            {
                Calls++;
                url = Uri.UnescapeDataString(url);
                if (url.Contains("suggest?q=茅場町&")) return Task.FromResult(Stops("茅場町", "x:A"));
                if (url.Contains("suggest?q=八潮&")) return Task.FromResult(Stops("八潮", "odpt-z:Z"));
                Assert.True(url.Contains("plan?from=x:A&to=odpt-z:Z&"));
                return Task.FromResult(url.Contains("type=arrival")
                    ? Train("x:A", 61000, 63000, true) : Train("x:A", 63900, 66200, false));
            }
        }

        [Test]
        public async Task RepeatsUseIndependentCopiesOnlyInTheSameSessionAndForExactConditions()
        {
            var service = new Service();
            var client = service.Client();
            var plan = Request();
            Assert.False(client.TryGetCached(plan, false, out _));
            Assert.AreEqual(0, service.Calls);
            var first = await client.SearchAsync(plan, false, CancellationToken.None);
            var text = first.route.Text;
            first.route.Text = "changed";
            Assert.True(client.TryGetCached(Request(), false, out var copy));
            Assert.AreEqual(text, copy.Text);
            Assert.True(copy.UsesOdpt);
            copy.Departure = Day;
            var second = await client.SearchAsync(plan, false, CancellationToken.None);
            Assert.AreEqual(Day.AddSeconds(63900), second.route.Departure);
            Assert.False(service.Client().TryGetCached(plan, false, out _));
            Assert.False(client.TryGetCached(plan, true, out _));
            foreach (var other in new[] { "明日茅場町から八潮まで17:45発", "茅場町から八潮まで17:44発",
                "八潮から茅場町まで17:45発", "東京から八潮まで17:45発", "茅場町から東京まで17:45発" })
            {
                Assert.True(YuiTransitPlan.TryResolveRequest(other, Day, out var different), other);
                Assert.False(client.TryGetCached(different, false, out _), other);
            }
            Assert.AreEqual(3, service.Calls);
            var arrival = await client.SearchAsync(plan, true, CancellationToken.None);
            Assert.AreEqual(Day.AddSeconds(61000), arrival.route.Departure);
            Assert.AreEqual(4, service.Calls);
        }

        [Test]
        public async Task RepeatedReadsDoNotRenewRouteOrStationLifetime()
        {
            var service = new Service();
            var client = service.Client();
            var plan = Request();
            await client.SearchAsync(plan, false, CancellationToken.None);
            service.Now = Day.AddSeconds(119);
            Assert.True(client.TryGetCached(plan, false, out _));
            service.Now = Day.AddMinutes(2);
            Assert.False(client.TryGetCached(plan, false, out _));
            await client.SearchAsync(plan, false, CancellationToken.None);
            Assert.AreEqual(4, service.Calls);
            service.Now = Day.AddMinutes(30);
            await client.SearchAsync(plan, false, CancellationToken.None);
            Assert.AreEqual(7, service.Calls);
            service.Now = Day.AddMinutes(29);
            Assert.False(client.TryGetCached(plan, false, out _));
            await client.SearchAsync(plan, false, CancellationToken.None);
            Assert.AreEqual(10, service.Calls);
        }

        [Test]
        public async Task ADepartedArrivalOptionIsNeverServedEvenInsideTheCacheLifetime()
        {
            var service = new Service { Now = Day.AddSeconds(60999) };
            var client = service.Client();
            var plan = Request();
            await client.SearchAsync(plan, true, CancellationToken.None);
            Assert.True(client.TryGetCached(plan, true, out _));
            service.Now = Day.AddSeconds(61001);
            Assert.False(client.TryGetCached(plan, true, out _));
            var retry = await client.SearchAsync(plan, true, CancellationToken.None);
            Assert.AreEqual(YuiTransitClient.Status.NoRoute, retry.status);
            Assert.AreEqual(4, service.Calls);
        }

        [Test]
        public async Task NinthJourneyEvictsOldestJourneyButRetainsStationIdentifiers()
        {
            var service = new Service();
            var client = service.Client();
            var first = Request();
            await client.SearchAsync(first, false, CancellationToken.None);
            for (int m = 37; m <= 44; m++)
            {
                Assert.True(YuiTransitPlan.TryResolveRequest($"茅場町から八潮まで17:{m}発", Day, out var plan));
                await client.SearchAsync(plan, false, CancellationToken.None);
                Assert.True(client.TryGetCached(plan, false, out _));
            }
            Assert.False(client.TryGetCached(first, false, out _));
            Assert.AreEqual(11, service.Calls);
        }

        [TestCase("cancel")]
        [TestCase("error")]
        [TestCase("empty")]
        public async Task IncompleteSearchNeverPopulatesTheCache(string reason)
        {
            var service = new Service();
            var plan = Request();
            using var cancel = new CancellationTokenSource();
            var client = new YuiTransitClient((url, token) =>
            {
                if (service.Calls != 2) return service.Fetch(url, token);
                service.Calls++;
                if (reason == "error") throw new HttpRequestException();
                if (reason == "cancel") cancel.Cancel();
                return Task.FromResult(reason == "empty" ? "{}" : Train("x:A", 63900, 66200, false));
            }, () => Day);
            try
            {
                var response = await client.SearchAsync(plan, false, cancel.Token);
                Assert.AreNotEqual("cancel", reason);
                Assert.IsNull(response.route);
            }
            catch (OperationCanceledException) { Assert.AreEqual("cancel", reason); }
            Assert.False(client.TryGetCached(plan, false, out _));
            var retry = await client.SearchAsync(plan, false, CancellationToken.None);
            Assert.AreEqual(YuiTransitClient.Status.Ok, retry.status);
            Assert.AreEqual(6, service.Calls);
            cancel.Cancel();
            try { await client.SearchAsync(plan, false, cancel.Token); Assert.Fail("Canceled cache hit"); }
            catch (OperationCanceledException) { }
            Assert.AreEqual(6, service.Calls);
        }

        [Test]
        public async Task AUsableTrainFromAPartialLookupIsNotReused()
        {
            var responses = new Queue<string>(new[] {
                Stops("茅場町", "x:A", "x:B"), Stops("八潮", "odpt-z:Z"), Train("x:A", 63900, 66200, false)
            });
            var client = new YuiTransitClient((url, _) => responses.Count > 0
                ? Task.FromResult(responses.Dequeue()) : throw new HttpRequestException(), () => Day);
            var plan = Request();
            var partial = await client.SearchAsync(plan, false, CancellationToken.None);
            Assert.AreEqual(YuiTransitClient.Status.Ok, partial.status);
            Assert.False(client.TryGetCached(plan, false, out _));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task StopsWithNoUniqueStation(bool unknownDestination)
        {
            int calls = 0;
            var client = new YuiTransitClient((url, _) => Task.FromResult(++calls == 1 && unknownDestination ?
                Stops("茅場町", "x:A") : Stops("違う駅", "x:B")));
            var answer = await client.SearchAsync(Request(), false, CancellationToken.None);
            Assert.AreEqual(unknownDestination ? 2 : 1, calls);
            Assert.AreEqual(unknownDestination ? YuiTransitClient.Status.DestinationUnknown : YuiTransitClient.Status.OriginUnknown, answer.status);
        }

        [Test]
        public async Task CapsRequestsAtBusyJunctions()
        {
            var pairs = new HashSet<string>();
            int calls = 0;
            var client = new YuiTransitClient((url, _) => {
                if (++calls == 1) return Task.FromResult(Stops("茅場町","x:A","x:B","x:C"));
                if (calls == 2) return Task.FromResult(Stops("八潮","y:1","y:2","y:3"));
                Assert.True(pairs.Add(url));
                return Task.FromResult("{}");
            });
            var answer = await client.SearchAsync(Request(), false, CancellationToken.None);
            Assert.AreEqual(YuiTransitClient.Status.NoRoute, answer.status);
            Assert.AreEqual(4, pairs.Count);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task FailureIsNotAnItinerary(bool timeout)
        {
            var client = new YuiTransitClient((url, _) => {
                if (timeout) throw new TaskCanceledException();
                throw new HttpRequestException();
            });
            var answer = await client.SearchAsync(Request(), false, CancellationToken.None);
            Assert.AreEqual(YuiTransitClient.Status.Unavailable, answer.status);
            Assert.Null(answer.route);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task CancellationStopsSubsequentRequests(bool cancelFirst)
        {
            using var cancel = new CancellationTokenSource();
            int calls = 0;
            var client = new YuiTransitClient((url, _) => {
                ++calls;
                cancel.Cancel();
                return Task.FromResult(Stops("茅場町", "x:A"));
            });
            if (cancelFirst) cancel.Cancel();
            try { await client.SearchAsync(Request(), false, cancel.Token); Assert.Fail("Unexpected response"); }
            catch (OperationCanceledException) { }
            Assert.AreEqual(cancelFirst ? 0 : 1, calls);
        }
    }
}
