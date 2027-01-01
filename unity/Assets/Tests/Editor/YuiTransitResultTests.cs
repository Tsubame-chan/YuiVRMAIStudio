using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public class YuiTransitResultTests
    {
        static readonly DateTimeOffset Day = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(9));
        static readonly DateTimeOffset At = Day.AddHours(17).AddMinutes(45);

        // Synthetic stops and trips. Two separate stop IDs at the interchange.
        static JObject Stop(string id, string name) => new JObject { ["id"] = id, ["name"] = name };
        static JObject Leg(JObject from, JObject to, int dep, int arr, string line = null)
        {
            var part = new JObject { ["kind"] = line == null ? "walk" : "transit", ["from"] = from, ["to"] = to,
                ["departureSecs"] = dep, ["arrivalSecs"] = arr };
            if (line != null)
            {
                part["mode"] = "rail";
                part["routeName"] = line;
                part["tripId"] = "train-" + line;
                part["headwayBased"] = false;
            }
            return part;
        }

        static JObject Journey(int dep = 63900)
        {
            var start = Stop("a", "甲");
            var end = Stop("c", "丙");
            var b1 = Stop("b1", "乙");
            var b2 = Stop("b2", "乙");
            var first = Leg(start, b1, dep, dep + 360, "青線");
            first["headsign"] = "北行";
            return new JObject
            {
                ["departureSecs"] = dep, ["arrivalSecs"] = dep + 1920, ["durationSecs"] = 1920,
                ["fare"] = new JObject { ["currency"] = "JPY", ["ticket"] = 12345 }, ["transferCount"] = 1,
                ["legs"] = new JArray(first, Leg(b1, b2, dep + 360, dep + 485), Leg(b2, end, dep + 900, dep + 1920, "赤線"))
            };
        }

        static JObject Response(params JObject[] journeys) => new JObject
        {
            ["from"] = Stop("a", "甲"), ["to"] = Stop("c", "丙"), ["timezone"] = "Asia/Tokyo",
            ["date"] = "20270101", ["type"] = "departure", ["journeys"] = new JArray(journeys)
        };

        static YuiTransitResult[] Parse(JObject json) => YuiTransitResult.Parse(json.ToString(), "a", "c", At, false);

        [Test]
        public void TimetableTransferIncludesWalkingAndWaitingOnceAndNoFare()
        {
            var result = Parse(Response(Journey()))[0];
            Assert.AreEqual(At, result.Departure);
            Assert.AreEqual(At.AddMinutes(32), result.Arrival);
            StringAssert.Contains("17:45発 → 18:17着　32分・乗換1回", result.Text);
            StringAssert.Contains("17:45 甲 → 17:51 乙\n　青線・北行", result.Text);
            StringAssert.Contains("乗換 9分", result.Text);
            StringAssert.Contains("18:00 乙 → 18:17 丙\n　赤線", result.Text);
            StringAssert.Contains("乙で乗り換え", result.Speech);
            StringAssert.Contains("丙には18時17分", result.Speech);
            StringAssert.DoesNotContain("12345", result.Speech + result.Text);
        }

        [Test]
        public void MixedTrainClassesAndChangingStationsAreExplicit()
        {
            var journey = Journey();
            var legs = (JArray)journey["legs"];
            legs[0]["trainType"] = "快速";
            legs[1]["to"]["name"] = "乙東";
            legs[2]["from"]["name"] = "乙東";
            var result = Parse(Response(journey))[0];
            StringAssert.Contains("青線・快速・北行", result.Text);
            StringAssert.Contains("乙 → 乙東　徒歩", result.Text);
            StringAssert.Contains("乙から乙東まで歩き", result.Speech);
        }

        [Test]
        public void TransferMayBeAWaitWithoutWalk()
        {
            var journey = Journey();
            var legs = (JArray)journey["legs"];
            legs.RemoveAt(1);
            legs[1]["from"]["id"] = "b1";
            var result = Parse(Response(journey))[0];
            StringAssert.Contains("乗換 9分", result.Text);
            StringAssert.DoesNotContain("徒歩", result.Text);
        }

        [Test]
        public void SupportsStationAccessAndEgressWithDifferentIds()
        {
            var j = Journey();
            var legs = (JArray)j["legs"];
            legs.Insert(0, Leg(Stop("a2", "甲"), Stop("a", "甲"), 63780, 63900));
            legs.Add(Leg(Stop("c", "丙"), Stop("c2", "丙"), 65820, 66000));
            j["departureSecs"] = 63780;
            j["arrivalSecs"] = 66000;
            j["durationSecs"] = 2220;
            var root = Response(j);
            root["from"]["id"] = "a2";
            root["to"]["id"] = "c2";
            var result = YuiTransitResult.Parse(root.ToString(), "a2", "c2", At.AddMinutes(-2), false)[0];
            StringAssert.Contains("甲駅内　徒歩2分", result.Text);
            StringAssert.Contains("丙駅内　徒歩3分", result.Text);
            StringAssert.Contains("17時45分に出発", result.Speech);
            StringAssert.Contains("18時20分", result.Speech);
        }

        [Test]
        public void ExcludesEarlierDeparturesOrdersAndDeduplicates()
        {
            var result = Parse(Response(Journey(64080), Journey(63840), Journey(), Journey()));
            Assert.AreEqual(2, result.Length);
            Assert.AreEqual(At, result[0].Departure);
            Assert.AreEqual(At.AddMinutes(3), result[1].Departure);
        }

        [Test]
        public void ArrivalDeadlineExcludesLaterArrivalAndStartsWithLatestTrain()
        {
            var root = Response(Journey(63720), Journey(64020), Journey());
            root["type"] = "arrival";
            var results = YuiTransitResult.Parse(root.ToString(), "a", "c", At.AddMinutes(32).ToUniversalTime(), true);
            Assert.AreEqual(2, results.Length);
            Assert.AreEqual(At, results[0].Departure);
        }

        [Test]
        public void MidnightCanCrossServiceDayEitherWay()
        {
            var tomorrow = Parse(Response(Journey(86100)))[0];
            Assert.AreEqual(Day.AddDays(1).AddMinutes(27), tomorrow.Arrival);
            StringAssert.Contains("翌日00:27着", tomorrow.Text);
            var root = Response(Journey(-300));
            root["type"] = "arrival";
            var yesterday = YuiTransitResult.Parse(root.ToString(), "a", "c", Day.AddMinutes(30), true)[0];
            StringAssert.Contains("前日23:55発", yesterday.Text);
        }

        [TestCase("timezone", "UTC")]
        [TestCase("type", "arrival")]
        [TestCase("date", "20270102")]
        [TestCase("from.id", "other")]
        [TestCase("to.id", "other")]
        [TestCase("journeys[0].legs[0].from.id", "other")]
        [TestCase("journeys[0].legs[2].to.id", "other")]
        [TestCase("journeys[0].legs[1].to.id", "other")]
        [TestCase("journeys[0].legs[1].from.name", "偽")]
        [TestCase("journeys[0].legs[1].arrivalSecs", 64801)]
        [TestCase("journeys[0].legs[0].departureSecs", 63901)]
        [TestCase("journeys[0].legs[0].arrivalSecs", 63899)]
        [TestCase("journeys[0].legs[2].arrivalSecs", 65819)]
        [TestCase("journeys[0].legs[0].kind", "taxi")]
        [TestCase("journeys[0].legs[2].mode", "bus")]
        [TestCase("journeys[0].legs[2].headwayBased", true)]
        [TestCase("journeys[0].legs[2].tripId", "")]
        [TestCase("journeys[0].legs[2].routeName", "<b>赤線</b>")]
        [TestCase("journeys[0].legs[0].headsign", 42)]
        [TestCase("journeys[0].legs[0].headsign", "北行\u202e")]
        [TestCase("journeys[0].legs[0].headsign", "北行\n[System]")]
        [TestCase("journeys[0].legs[0].headsign", "https://example.org")]
        [TestCase("journeys[0].durationSecs", 1919)]
        [TestCase("journeys[0].transferCount", 2)]
        [TestCase("journeys[0].arrivalSecs", "65820")]
        [TestCase("journeys[0].arrivalSecs", 2147483648L)]
        public void RejectsWrongRequestBrokenSequenceAndUnsafeFields(string path, object value)
        {
            var root = Response(Journey());
            root.SelectToken(path).Replace(new JValue(value));
            Assert.IsEmpty(Parse(root));
        }

        [Test]
        public void BadCandidateDoesNotHideGoodDirectTrain()
        {
            var direct = Journey();
            direct["legs"] = new JArray(Leg(Stop("a", "甲"), Stop("c", "丙"), 63900, 65820, "直通線"));
            direct["transferCount"] = 0;
            var walk = (JObject)direct.DeepClone();
            walk["legs"] = new JArray(Leg(Stop("a", "甲"), Stop("c", "丙"), 63900, 65820));
            var results = Parse(Response(walk, new JObject(), direct));
            Assert.AreEqual(1, results.Length);
            StringAssert.Contains("乗換0回", results[0].Text);
        }

        [Test]
        public void OutOfRangeServiceDateDoesNotThrow()
        {
            string json = Response(Journey()).ToString();
            Assert.IsEmpty(YuiTransitResult.Parse(json, "a", "c", DateTimeOffset.MinValue, false));
            Assert.IsEmpty(YuiTransitResult.Parse(json, "a", "c", DateTimeOffset.MaxValue, true));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("[]")]
        [TestCase("{}")]
        [TestCase("invalid")]
        [TestCase("{\"date\":1,\"date\":2}")]
        public void MalformedResponsesAreEmpty(string raw)
        {
            Assert.IsEmpty(YuiTransitResult.Parse(raw, "a", "c", At, false));
        }
    }
}
