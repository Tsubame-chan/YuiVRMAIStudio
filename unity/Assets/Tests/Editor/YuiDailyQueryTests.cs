using System;
using NUnit.Framework;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiDailyQueryTests
    {
        static readonly DateTimeOffset Now = new DateTimeOffset(2027, 1, 1, 7, 30, 0, TimeSpan.Zero);
        [TestCase("現在の端末の現在地の情報を取得して、ここの天気を教えて", "今日")]
        [TestCase("ここの天気を教えて", "今日")]
        [TestCase("現在地の明日の天気", "明日")]
        [TestCase("この辺りの天気は？", "今日")]
        [TestCase("今日の天気", null)]
        [TestCase("位置情報を使わずに現在地の天気を調べて", null)]
        [TestCase("現在地の天気を英訳して", null)]
        [TestCase("ここから駅まで教えて", null)]
        [TestCase("/search ここの天気", null)]
        public void OnlyExplicitLocalWeatherUsesLocation(string query, string day)
            => Assert.AreEqual(day, YuiDailyQuery.Resolve(query, null, Now).DeviceWeatherDay);

        [TestCase("埼玉県八潮市","110000")]
        [TestCase("東京都千代田区","130000")]
        [TestCase("北海道札幌市中央区","016000")]
        [TestCase("神奈川県横浜市西区","140000")]
        [TestCase("兵庫県神戸市中央区","280000")]
        [TestCase("兵庫県神戸市","280000")]
        [TestCase("広島県広島市中区","340000")]
        [TestCase("広島県広島市","340000")]
        public void DeviceForecastIsResolvedWithoutEmbeddingPlaceInUrlOrHeading(string place, string code)
        {
            Assert.IsTrue(YuiJapanForecast.TryForDevice(place,"今日",out var forecast));
            StringAssert.Contains(code, forecast.Url);
            StringAssert.DoesNotContain(place,forecast.Url);
            StringAssert.DoesNotContain(place,forecast.Area);
        }
        [TestCase("架空県架空市")]
        [TestCase("東京都")]
        [TestCase("東京都千代田区丸の内")]
        [TestCase("兵庫県神戸市架空区")]
        [TestCase("宮城県仙台市")]
        [TestCase(null)]
        public void UnresolvedDeviceAreaDoesNotGuess(string place)
            => Assert.IsFalse(YuiJapanForecast.TryForDevice(place,"今日",out _));

        [TestCase("今日の日付と、今の時刻を教えて")]
        [TestCase("今何時？")]
        [TestCase("今日の日付は？")]
        public void WebClock(string query) => Assert.IsTrue(YuiDailyQuery.Resolve(query,null, Now).Clock);
        [TestCase("/search 今何時？")]
        [TestCase("開始から終了まで何分？")]
        [TestCase("今何時？を翻訳して")]
        [TestCase("今日は何日？検索しないで")]
        public void NoAutomaticService(string query)
        {
            var q = YuiDailyQuery.Resolve(query, null, Now);
            Assert.IsFalse(q.Clock);
            Assert.IsNull(q.Forecast);
            Assert.IsNull(q.Trip);
        }
        [Test]
        public void WeatherAfterLocationPrompt()
        {
            var day = YuiDailyQuery.Resolve("明日の天気は？",null,Now).AskWeatherDay;
            Assert.AreEqual("明日",day);
            Assert.NotNull(YuiDailyQuery.Resolve("東京",day,Now).Forecast);
        }

        [TestCase("明日は？", "明日")]
        [TestCase("じゃあ、明後日", "明後日")]
        [TestCase("あしたの天気はどう？", "明日")]
        [TestCase("明日も同じ場所の天気を教えて", "明日")]
        [TestCase("では、今日は？", "今日")]
        public void ReusesForecastZoneWithoutLookingUpDeviceAgain(string question, string day)
        {
            var history = new YuiDailyContext();
            Assert.IsTrue(YuiJapanForecast.TryForDevice("東京都千代田区", "今日", out var local));
            history.Remember(Now, forecast: local);
            var q = history.Resolve(question, Now.AddMinutes(1));
            Assert.IsNull(q.DeviceWeatherDay);
            Assert.IsNull(q.AskWeatherDay);
            Assert.AreEqual(local.Area, q.Forecast.Area);
            Assert.AreEqual(local.Url, q.Forecast.Url);
            StringAssert.DoesNotContain("千代田区", q.Forecast.Area);
            var format = typeof(YuiJapanForecast).GetMethod("Format",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            StringAssert.Contains(day, (string)format.Invoke(q.Forecast, new object[] { "[]", Now }));
        }

        [Test]
        public void FreshPlaceOrExplicitDeviceRequestWinsOverPreviousWeather()
        {
            var history = new YuiDailyContext();
            history.Remember(Now, forecast: YuiDailyQuery.Resolve("東京の天気", null, Now).Forecast);
            StringAssert.Contains("大阪", history.Resolve("明日の大阪の天気は？", Now).Forecast.Area);
            Assert.AreEqual("明日", history.Resolve("現在地の明日の天気は？", Now).DeviceWeatherDay);
            history.Remember(Now, awaitingPlace: "明日");
            Assert.NotNull(history.Resolve("東京都千代田区です。", Now).Forecast);
            StringAssert.Contains("八潮市", history.Resolve("八潮市でお願いします", Now).Forecast.Area);
            Assert.AreEqual("明日", history.Resolve("府中市", Now).AskWeatherDay);
            Assert.IsNull(history.Resolve("東京都千代田区です。", Now.AddMinutes(5)).Forecast);
        }

        [TestCase("じゃあ18時半到着で", "2027-01-02 18:30", true)]
        [TestCase("１９：１０発にして", "2027-01-02 19:10", false)]
        [TestCase("明後日なら？", "2027-01-03 17:45", false)]
        [TestCase("到着に変更して", "2027-01-02 17:45", true)]
        [TestCase("到着時刻を18時に変更して", "2027-01-02 18:00", true)]
        [TestCase("到着は午後7時", "2027-01-02 19:00", true)]
        [TestCase("明日の18時までに", "2027-01-02 18:00", true)]
        public void ChangesOnlySpecifiedRailConditions(string question, string expected, bool arrival)
        {
            var history = new YuiDailyContext();
            var trip = YuiDailyQuery.Resolve("明日17時45分発、茅場町駅から八潮駅まで",null, Now).Trip;
            history.Remember(Now, trip: trip);
            var next = history.Resolve(question, Now).Trip;
            Assert.IsNotNull(next);
            Assert.AreEqual("茅場町", next.Origin);
            Assert.AreEqual("八潮", next.Destination);
            Assert.AreEqual(expected, next.WhenJst.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
            Assert.AreEqual(arrival, next.ArriveBy);
            Assert.IsFalse(next.DepartureOrArrivalUnspecified);
        }

        [Test]
        public void RemembersChoiceFromArrivalDialogButNotAcrossHistoryBoundaries()
        {
            var history = new YuiDailyContext();
            var trip = YuiDailyQuery.Resolve("明日17時45分に茅場町から八潮まで", null, Now).Trip;
            Assert.IsTrue(trip.DepartureOrArrivalUnspecified);
            history.Remember(Now, trip: trip, arriveBy: true);
            Assert.IsTrue(history.Resolve("19時で", Now).Trip.ArriveBy);
            Assert.IsNull(history.Resolve("19時で", Now.AddMinutes(5)).Trip);
            Assert.IsNull(history.Resolve("19時で", Now.AddSeconds(-1)).Trip);
            history.Clear();
            Assert.IsNull(history.Resolve("19時で", Now).Trip);
        }

        [TestCase(YuiTransitClient.Status.Ok, true)]
        [TestCase(YuiTransitClient.Status.NoRoute, true)]
        [TestCase(YuiTransitClient.Status.OriginUnknown, false)]
        [TestCase(YuiTransitClient.Status.DestinationUnknown, false)]
        [TestCase(YuiTransitClient.Status.Unavailable, false)]
        public void RescheduleOnlyWhenStationPairWasResolved(YuiTransitClient.Status status, bool keep)
        {
            var history = new YuiDailyContext();
            var requested = history.Resolve("明日17時45分に茅場町から八潮まで", Now).Trip;
            history.RememberTransit(Now, requested, true, status);
            var retry = history.Resolve("じゃあ18時半で", Now.AddMinutes(1)).Trip;
            Assert.AreEqual(keep, retry != null);
            if (!keep) return;
            Assert.AreEqual("茅場町", retry.Origin);
            Assert.AreEqual("八潮", retry.Destination);
            Assert.AreEqual(requested.WhenJst.AddMinutes(45), retry.WhenJst);
            Assert.IsTrue(retry.ArriveBy);
        }

        [TestCase("明日は仕事です")]
        [TestCase("明日は何曜日？")]
        [TestCase("明日の天気を英訳して")]
        [TestCase("18時の会議はどう？")]
        [TestCase("18時到着で検索しないで")]
        [TestCase("明日と明後日は？")]
        [TestCase("25時に到着して")]
        [TestCase("今日の10時発で")]
        [TestCase("/search 明日は？")]
        public void DoesNotBorrowAnAreaOrStationsForOtherTasks(string question)
        {
            var history = new YuiDailyContext();
            history.Remember(Now, trip: YuiDailyQuery.Resolve("明日17時45分発、茅場町駅から八潮駅まで", null, Now).Trip);
            Assert.IsNull(history.Resolve(question, Now).Trip);
            history.Remember(Now, forecast: YuiDailyQuery.Resolve("東京の天気", null, Now).Forecast);
            Assert.IsNull(history.Resolve(question, Now).Forecast);
        }
        [TestCase("茅場町駅から八潮駅まで何分？")]
        [TestCase("明日17時45分発、茅場町駅から八潮駅まで")]
        public void Rail(string question) => Assert.IsNotNull(YuiDailyQuery.Resolve(question,null,Now).Trip);
        [TestCase("日本製で65インチの有機ELテレビ、評判の良い候補を比較して。", true)]
        [TestCase("日本製のテレビをもう一度探して", false)]
        [TestCase("このメールを使って日本製テレビの価格を検索して",false)]
        [TestCase("/search 日本製のテレビ",false)]
        [TestCase("最新のテレビの価格を調べて",false)]
        [TestCase("https://example.com でテレビを比較",false)]
        public void ProductConsentEligibility(string message, bool allowed)
            => Assert.AreEqual(allowed,YuiDailyQuery.SimpleProduct(message));
    }
}
