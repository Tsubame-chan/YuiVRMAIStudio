using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public class YuiTransitStationsTests
    {
        private static JObject Station(string id, string name = "茅場町", double lat = 35.680346, double lon = 139.77927)
        {
            return new JObject
            {
                ["id"] = id, ["kind"] = "station", ["name"] = name, ["lat"] = lat, ["lon"] = lon
            };
        }

        private static string[] Resolve(string name, params JObject[] rows)
        {
            var json = new JObject { ["stations"] = new JArray(rows) };
            return YuiTransitStations.Resolve(json.ToString(Formatting.None), name);
        }

        [TestCase("茅場町")]
        [TestCase(" 茅場町駅 ")]
        public void PreservesBothRailLinesInOrderAndIgnoresNearbyNamesAndBusStops(string name)
        {
            const string tozai = "odpt-tokyo-metro-part-01:odpt.Station:TokyoMetro.Tozai.Kayabacho";
            const string hibiya = "odpt-tokyo-metro-part-02:odpt.Station:TokyoMetro.Hibiya.Kayabacho";
            var first = Station(tozai);
            first["feedId"] = "odpt-tokyo-metro-part-01";
            var bus = Station("mdb-3175-part-04:0378", lat: 34);
            bus["kind"] = "stop";
            CollectionAssert.AreEqual(new[] { tozai, hibiya }, Resolve(name, bus, Station("other:1", "茅場町駅"),
                first, Station("other:2", "茅場町西"), Station(hibiya, lat: 35.679078, lon: 139.779619), first));
        }

        [Test]
        public void AcceptsStationSuffixWhenNoExactLabelExists()
        {
            const string id = "odpt-mir:odpt.Station:MIR.TsukubaExpress.Yashio";
            CollectionAssert.AreEqual(new[] { id }, Resolve("八潮駅", Station(id, "八潮駅", 35.80786, 139.84483)));
            Assert.IsEmpty(Resolve("八潮", Station(id, "八潮南")));
        }

        [Test]
        public void RejectsDistantNamesakesEvenWhenConnectedByIntermediateCandidate()
        {
            Assert.IsEmpty(Resolve("茅場町", Station("a:1"), Station("b:2", lon: 135)));
            Assert.IsEmpty(Resolve("茅場町", Station("a:1"), Station("b:2", lat: 35.683), Station("c:3", lat: 35.686)));
            Assert.IsEmpty(Resolve("茅場町", Station("a:1"), Station("a:1", lon: 140)));
        }

        [TestCase("a:one&to=other")]
        [TestCase("a:one%26")]
        [TestCase("a:one\n")]
        [TestCase("a:one?")]
        [TestCase("a:one/../two")]
        [TestCase("geo:123")]
        [TestCase("123")]
        [TestCase("")]
        [TestCase(null)]
        public void RejectsInvalidIdsEvenBesideValidMatch(string id)
        {
            Assert.IsEmpty(Resolve("茅場町", Station("metro:1"), Station(id)));
        }

        [Test]
        public void RejectsInconsistentOrInvalidStationData()
        {
            var mismatch = Station("rail:1");
            mismatch["feedId"] = "bus";
            Assert.IsEmpty(Resolve("茅場町", mismatch));
            Assert.IsEmpty(Resolve("茅場町", Station("rail:1", lat: 0)));
            Assert.IsEmpty(Resolve("茅場町", Station("rail:1", lon: 181)));
            var invalid = Station("rail:2");
            invalid["lat"] = "35.68";
            Assert.IsEmpty(Resolve("茅場町", invalid));
            invalid.Remove("lat");
            Assert.IsEmpty(Resolve("茅場町", invalid));
            var tooMany = new JObject[31];
            for (int i = 0; i < tooMany.Length; i++) tooMany[i] = Station("rail:" + i);
            Assert.IsEmpty(Resolve("茅場町", tooMany));
            Assert.IsEmpty(Resolve("駅", Station("rail:1", "駅")));
        }

        [TestCase(null)]
        [TestCase("[]")]
        [TestCase("{")]
        [TestCase("{\"stations\":{}}")]
        [TestCase("{\"stations\":[{\"kind\":\"station\",\"name\":\"茅場町\",\"id\":{}}]}")]
        public void ReturnsNoCandidatesForMalformedResponses(string json)
        {
            Assert.IsEmpty(YuiTransitStations.Resolve(json, "茅場町"));
        }
    }
}
