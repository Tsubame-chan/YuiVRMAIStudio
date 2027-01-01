using System;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiJapanForecastTests
    {
        private static YuiJapanForecast Resolve(string query)
        {
            Assert.IsTrue(YuiJapanForecast.TryResolve(query, out var forecast), query);
            return forecast;
        }

        [TestCase("今日の東京の天気を教えてください", "130000", "東京地方")]
        [TestCase("東京都新宿区は明日、傘がいる？", "130000", "東京地方")]
        [TestCase("明日、横浜の時間帯別の降水確率は？", "140000", "東部")]
        [TestCase("北海道札幌市の天気はどうですか？", "016000", "石狩地方")]
        [TestCase("帯広は雪降る？", "014030", "十勝地方")]
        [TestCase("仙台の天気", "040000", "東部・西部")]
        [TestCase("名古屋は晴れる？", "230000", "西部")]
        [TestCase("京都市の天気予報", "260000", "南部")]
        [TestCase("明後日の大阪の天気は？", "270000", "大阪府")]
        [TestCase("神戸の天気", "280000", "南部")]
        [TestCase("福岡市の天気", "400000", "福岡地方")]
        [TestCase("奄美市 天気", "460040", "奄美地方")]
        [TestCase("那覇の天気", "471000", "本島中南部")]
        [TestCase("石垣島の天気", "474000", "石垣島地方")]
        public void LocalResolutionSelectsOfficialAreaAndNoUserText(string text, string office, string area)
        {
            var f = Resolve(text);
            Assert.AreEqual("https://www.jma.go.jp/bosai/forecast/#area_type=offices&area_code=" + office, f.Url);
            StringAssert.Contains(area, f.Area);
        }

        [TestCase(null)]
        [TestCase("ここは明日、雨？")]
        [TestCase("明日の天気を教えて")]
        [TestCase("昨日の東京の天気")]
        [TestCase("明日と明後日の東京の天気")]
        [TestCase("東京と大阪の天気")]
        [TestCase("北海道の天気")]
        [TestCase("沖縄の天気")]
        [TestCase("東京都府中市の天気")]
        [TestCase("東京ディズニーランドの天気")]
        [TestCase("来週の京都の天気")]
        [TestCase("明日9時の東京の天気")]
        [TestCase("東京の気温")]
        [TestCase("東京の天気を題材に詩を書いて")]
        [TestCase("https://example.test/?東京の天気")]
        [TestCase("/search 東京の天気")]
        public void DoesNotGuessPlacesDatesOrIntents(string text)
        {
            Assert.IsFalse(YuiJapanForecast.TryResolve(text, out var result));
            Assert.IsNull(result);
        }

        private const string Fixture = @"[{'reportDatetime':'2026-12-31T17:00:00+09:00','timeSeries':[
          {'timeDefines':['2026-12-31T18:00:00+09:00','2027-01-01T00:00:00+09:00','2027-01-01T06:00:00+09:00','2027-01-01T12:00:00+09:00','2027-01-01T18:00:00+09:00'],
           'areas':[{'area':{'name':'東京地方','code':'130010'},'pops':['80','50','10','','0']}]},
          {'timeDefines':['2026-12-31T17:00:00+09:00','2027-01-01T00:00:00+09:00','2027-01-02T00:00:00+09:00'],
           'areas':[{'area':{'name':'伊豆諸島北部','code':'130020'},'weathers':['雪','雪','雪']},
                    {'area':{'name':'東京地方','code':'130010'},'weathers':['雨','くもり','晴れ']}]}
        ]},{'timeSeries':[{'timeDefines':['2027-01-02T00:00:00+09:00'],'areas':[{'area':{'code':'130010','name':'東京地方'},'pops':['90']}]}]}]";

        private static string Format(string text, string json = Fixture, string now = "2026-12-31T16:30:00Z")
        {
            var method = typeof(YuiJapanForecast).GetMethod("Format", BindingFlags.Instance | BindingFlags.NonPublic);
            return (string)method.Invoke(Resolve(text), new object[] { json, DateTimeOffset.Parse(now) });
        }

        [Test] public void MidnightUsesJstDatesAndSixHourWindowsWithMatchingAreaCodes()
        {
            var result = Format("今日の東京の天気");
            StringAssert.Contains("1月1日（今日）", result);
            StringAssert.Contains("くもり", result);
            StringAssert.Contains("0〜6時 50%、6〜12時 10%、12〜18時 未確認、18〜24時 0%", result);
            StringAssert.DoesNotContain("発表（日本時間）", result);
            StringAssert.DoesNotContain("気象庁", result);
            StringAssert.StartsWith("東京　1月1日", result);
            StringAssert.DoesNotContain("雪", result);
            StringAssert.DoesNotContain("80%", result);
            StringAssert.DoesNotContain("http", result);
        }

        [Test] public void DoesNotReplaceMissingShortRangeValuesWithWeeklyOrAdjacentDates()
        {
            var tomorrow = Format("明日の東京の天気");
            StringAssert.Contains("晴れ", tomorrow);
            StringAssert.Contains("未確認", tomorrow);
            StringAssert.DoesNotContain("%", tomorrow);
            var later = Format("明後日の東京の天気");
            StringAssert.Contains("天気未確認", later);
            StringAssert.DoesNotContain("%", later);
        }

        [Test] public void PrefectureIncludesMultipleZonesWithoutPickingOneAsRepresentative()
        {
            var result = Format("東京都の天気");
            StringAssert.Contains("東京地方　くもり", result);
            StringAssert.Contains("伊豆諸島北部　雪", result);
            StringAssert.Contains("小笠原諸島　天気未確認", result);
        }

        [Test] public void RejectsOldFutureMalformedAndMismatchedBulletins()
        {
            foreach (var result in new[] {
                Format("東京の天気", Fixture, "2027-01-01T05:01:00+09:00"),
                Format("東京の天気", Fixture, "2026-12-31T16:59:00+09:00"),
                Format("東京の天気", "{broken"), Format("東京の天気", "[]"),
                Format("東京の天気", Fixture.Replace("130010", "130020")),
                Format("東京の天気", Fixture.Replace("+09:00", ""))
            })
            {
                StringAssert.Contains("未確認", result);
                StringAssert.DoesNotContain("%", result);
            }
        }

        [Test] public void CancelledRequestStopsBeforeConnecting()
        {
            var f = Resolve("東京の天気");
            Assert.Catch<OperationCanceledException>(() => f.FetchAsync(new CancellationToken(true)).GetAwaiter().GetResult());
        }
    }
}

