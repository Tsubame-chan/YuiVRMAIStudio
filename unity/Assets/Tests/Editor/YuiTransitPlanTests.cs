using System;
using NUnit.Framework;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public class YuiTransitPlanTests
    {
        // 2026-12-31 16:20 JST, independently of the device's time zone.
        private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 31, 7, 20, 42, TimeSpan.Zero);

        [TestCase("茅場町駅から八潮駅まで何分？", false)]
        [TestCase("茅場町から八潮まで何分？", true)]
        [TestCase("茅場町から八潮まで、何分ぐらいかかりますか？", true)]
        [TestCase("茅場町から八潮までの所要時間を教えて", true)]
        [TestCase("茅場町から八潮までどれくらいかかる？", true)]
        [TestCase("茅場町から八潮まで電車で何分？", false)]
        [TestCase("今から茅場町駅から八潮駅へ", false)]
        [TestCase("茅場町から八潮まで", true)]
        [TestCase("茅場町から八潮までの乗換案内", false)]
        [TestCase("茅場町駅から八潮駅までの乗換案内をお願いします", false)]
        [TestCase("茅場町から八潮まで17:45発", false)]
        [TestCase("茅場町から八潮まで18時30分着", false)]
        [TestCase("茅場町駅から八潮駅まで18:30", true)]
        [TestCase("茅場町駅から埼玉県八潮市にある八潮駅まで", true)]
        [TestCase("茅場町の駅を出て、そこから八潮駅、つくばエクスプレス線ですね。乗り換えの案内をお願いします。", true)]
        public void StandingGrantStillRequiresReviewForAmbiguousRequests(string query, bool review)
        {
            Assert.IsTrue(YuiTransitPlan.TryResolveRequest(query, Now, out var plan));
            Assert.AreEqual("茅場町", plan.Origin);
            Assert.AreEqual("八潮", plan.Destination);
            Assert.AreEqual(review, plan.RequiresReview);
        }

        [TestCase("名古屋から四日市まで何分？", "名古屋", "四日市")]
        [TestCase("東京から品川まで何分で着く？", "東京", "品川")]
        [TestCase("横浜から渋谷まで何分かかるんですか？", "横浜", "渋谷")]
        public void StationlessDurationUsesOnlyTheTwoLabels(string query, string origin, string destination)
        {
            Assert.IsTrue(YuiTransitPlan.TryResolveRequest(query, Now, out var plan));
            Assert.AreEqual(origin, plan.Origin);
            Assert.AreEqual(destination, plan.Destination);
            Assert.IsTrue(plan.RequiresReview);
            Assert.AreEqual(Now.Hour + 9, plan.WhenJst.Hour);
            Assert.AreEqual(Now.Minute, plan.WhenJst.Minute);
        }

        [TestCase("すみません茅場町駅から八潮駅まで17時45分発", "2026-12-31 17:45", true, false, false)]
        [TestCase("今から茅場町から八潮まで", "2026-12-31 16:20", true, false, false)]
        [TestCase("じゃあちょっと調べてほしいんですが、17時45分に茅場町の駅を出て、そこから埼玉県八潮市にある八潮駅、つくばエクスプレス線ですね。こちらに向かって移動しようと思います。乗り換えの案内をお願いします。", "2026-12-31 17:45", true, false, false)]
        [TestCase("茅場町から八潮まで17:45発", "2026-12-31 17:45", true, false, false)]
        [TestCase("明日17時45分に茅場町から八潮まで", "2027-01-01 17:45", false, false, true)]
        [TestCase("茅場町駅から八潮まで１７：４５着", "2026-12-31 17:45", true, true, false)]
        [TestCase("茅場町から八潮駅に8時までに着きたい", "2027-01-01 08:00", true, true, false)]
        [TestCase("茅場町駅から八潮駅まで 16時20分", "2026-12-31 16:20", true, false, true)]
        [TestCase("茅場町→八潮", "2026-12-31 16:20", true, false, false)]
        [TestCase("茅場町から八潮まで", "2026-12-31 16:20", true, false, false)]
        [TestCase("乗換案内：茅場町から八潮", "2026-12-31 16:20", true, false, false)]
        [TestCase("17:45に茅場町から八潮までに着きたい", "2026-12-31 17:45", true, true, false)]
        [TestCase("今日、茅場町から八潮までの行き方", "2026-12-31 16:20", false, false, false)]
        [TestCase("明後日の午後2時半発、茅場町から八潮まで", "2027-01-02 14:30", false, false, false)]
        [TestCase("1/2茅場町駅から八潮駅まで 午前12時着", "2027-01-02 00:00", false, true, false)]
        [TestCase("2028-02-29に茅場町から八潮へ午前10時着", "2028-02-29 10:00", false, true, false)]
        public void RequestUsesOnlyStationNamesAndJapanLocalTime(string query, string expected,
            bool omitted, bool arrive, bool unspecified)
        {
            Assert.IsTrue(YuiTransitPlan.TryResolveRequest(query, Now, out var plan));
            Assert.AreEqual("茅場町", plan.Origin);
            Assert.AreEqual("八潮", plan.Destination);
            Assert.AreEqual(expected, plan.WhenJst.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
            Assert.AreEqual(TimeSpan.FromHours(9), plan.WhenJst.Offset);
            Assert.AreEqual(0, plan.WhenJst.Second);
            Assert.AreEqual(omitted, plan.DateOmitted);
            Assert.AreEqual(arrive, plan.ArriveBy);
            Assert.AreEqual(unspecified, plan.DepartureOrArrivalUnspecified);
        }

        [Test]
        public void JapanCalendarCanAlreadyBeOnTheNextDay()
        {
            Assert.IsTrue(YuiTransitPlan.TryResolveRequest("今日1時発、東京駅から品川駅まで", Now.AddHours(8), out var plan));
            Assert.AreEqual(new DateTimeOffset(2027, 1, 1, 1, 0, 0, TimeSpan.FromHours(9)), plan.WhenJst);
            Assert.IsFalse(YuiTransitPlan.TryResolve("茅場町から八潮まで17:45発", out _));
        }

        [TestCase("茅場町から八潮まで今日9時発")]
        [TestCase("茅場町から八潮まで明日")]
        [TestCase("2025年1月3日茅場町から八潮まで9時")]
        [TestCase("2月29日茅場町から八潮まで9時")]
        [TestCase("茅場町駅から八潮駅まで朝8時着")]
        [TestCase("茅場町から八潮まで北千住を経由して")]
        [TestCase("茅場町から八潮までの運賃")]
        [TestCase("茅場町から八潮まで行くのはやめた")]
        [TestCase("茅場町駅から八潮駅まで楽しかったね")]
        [TestCase("茅場町から八潮まで行くのに何キロ？")]
        [TestCase("朝から晩まで")]
        [TestCase("月曜から金曜まで")]
        [TestCase("開始から終了まで")]
        [TestCase("仕事開始から終了まで何分？")]
        [TestCase("開演から終演まで何分？")]
        [TestCase("注文から発送までどれくらい？")]
        [TestCase("自宅から八潮まで何分？")]
        [TestCase("機密情報から個人情報まで電車で何分？")]
        [TestCase("茅場町駅から八潮駅まで何分後に電車が来る？")]
        [TestCase("茅場町から八潮まで何分かかった？")]
        [TestCase("/search 茅場町駅から八潮駅まで17:45発")]
        [TestCase("春から夏まで")]
        [TestCase("一月から三月まで")]
        [TestCase("コーヒーからビールまで")]
        [TestCase("茅場町から八潮まで1時間で行く")]
        [TestCase("東京駅から大阪駅まで飛行機で行きたい")]
        [TestCase("茅場町から八潮まで午後5時過ぎの電車")]
        [TestCase("茅場町駅から八潮駅まで東京を通る電車で")]
        [TestCase("大阪駅から東京駅までの行き方を検索しなくていいよ")]
        [TestCase("今日は疲れたからコーヒーが飲みたい")]
        [TestCase("茅場町から自宅まで17時発")]
        [TestCase("明日8時と9時の茅場町駅から八潮駅までの電車")]
        public void RequestDoesNotGuessOrSearchUnrelatedTopics(string query)
        {
            Assert.IsFalse(YuiTransitPlan.TryResolveRequest(query, Now, out var plan));
            Assert.IsNull(plan);
        }

        [TestCase("１６時１２分に金沢の駅を出て、そこから富山県富山市にある富山駅、北陸新幹線ですね。そこへ向かいます。乗り換えの案内をお願いします。",
            "金沢駅", "富山駅 富山県富山市", "日付未指定・16:12発希望・路線は要確認")]
        [TestCase("明日西船橋駅から千葉駅に8時着で", "西船橋駅", "千葉駅", "明日・08:00着希望")]
        [TestCase("明後日の午後2時半発、博多駅から小倉駅まで", "博多駅", "小倉駅", "明後日・14:30発希望")]
        [TestCase("/search 4月1日 札幌駅 → 小樽駅 07:20出発", "札幌駅", "小樽駅", "4月1日・07:20発希望")]
        [TestCase("2028-02-29に盛岡駅から仙台駅へ午前12時15分着", "盛岡駅", "仙台駅", "2028-02-29・00:15着希望")]
        [TestCase("5/3の京都駅から大阪駅までの乗換案内", "京都駅", "大阪駅", "5/3・時刻未指定")]
        [TestCase("今日、広島駅から福山駅まで。午後12時頃に出発", "広島駅", "福山駅", "今日・12:00頃発希望")]
        [TestCase("品川駅から川崎駅に18:45までに着きたい", "品川駅", "川崎駅", "日付未指定・18:45までに着希望")]
        [TestCase("さいたま新都心駅から大宮駅まで 11:05", "さいたま新都心駅", "大宮駅", "日付未指定・11:05（発着未指定）")]
        [TestCase("乗り換え案内、名古屋駅から岐阜駅まで", "名古屋駅", "岐阜駅", "日付未指定・時刻未指定")]
        [TestCase("山形駅を8時に出て米沢駅に向かう", "山形駅", "米沢駅", "日付未指定・08:00発希望")]
        [TestCase("乗換案内：午前10時出発、鹿児島中央駅から宮崎駅へ", "鹿児島中央駅", "宮崎駅", "日付未指定・10:00発希望")]
        [TestCase("高崎駅から熊谷駅まで、9時までに出発", "高崎駅", "熊谷駅", "日付未指定・09:00までに発希望")]
        [TestCase("今日10時頃に広島駅を出て、福山駅に行く", "広島駅", "福山駅", "今日・10:00頃発希望")]
        public void LocalDirectionsCarryOnlyConfirmedStationLabels(string query, string from, string to, string when)
        {
            Assert.IsTrue(YuiTransitPlan.TryResolve(query, out var plan));
            Assert.IsTrue(plan.RequiresReview);
            Assert.AreEqual("https://www.google.com/maps/dir/?api=1&origin=" + Uri.EscapeDataString(from)
                + "&destination=" + Uri.EscapeDataString(to) + "&travelmode=transit", plan.Url);
            Assert.AreEqual(from + " → " + to + "｜" + when, plan.Summary);
            StringAssert.Contains("Google マップ", plan.LinkLabel);
            StringAssert.Contains(when == "日付未指定・時刻未指定" ? "日時を指定" : "日時は再指定", plan.LinkLabel);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("最寄り駅から博多駅まで")]
        [TestCase("自宅から博多駅まで")]
        [TestCase("西船橋駅から自宅近くの千葉駅へ")]
        [TestCase("広島駅から出発する電車")]
        [TestCase("東京駅と大阪駅の違い")]
        [TestCase("岡山駅から岡山駅へ")]
        [TestCase("長野駅から上田駅を経由して佐久平駅へ")]
        [TestCase("長野駅から軽井沢経由で佐久平駅へ")]
        [TestCase("松本駅から長野か上田駅へ")]
        [TestCase("博多駅から小倉駅か門司港へ")]
        [TestCase("前橋駅から高崎駅前のホテルまで")]
        [TestCase("小倉駅から博多駅まで車で")]
        [TestCase("小倉駅から博多駅まで歩いて")]
        [TestCase("新大阪駅から京都駅までを翻訳して")]
        [TestCase("松本駅から長野駅まで。検索しないで")]
        [TestCase("あしたか明後日 大分駅から別府駅へ")]
        [TestCase("明日札幌駅から小樽駅まで、8時か9時に出発")]
        [TestCase("2027年2月29日高松駅から松山駅まで")]
        [TestCase("12月32日高松駅から松山駅まで")]
        [TestCase("24:80高松駅から松山駅へ")]
        [TestCase("高松駅から松山駅へ16時75分に出発")]
        [TestCase("午後13時発で高松駅から松山駅へ")]
        [TestCase("鹿児島中央駅から熊本駅まで、来週の終電で")]
        [TestCase("福井駅から敦賀駅に行きたい https://example.com/")]
        [TestCase("小倉駅から博多駅まで&origin=bogus")]
        [TestCase("小倉駅から博多駅までの天気は？")]
        [TestCase("川崎駅から小田原駅までを歩く")]
        [TestCase("川崎駅から小田原駅、文書を読んで")]
        public void AmbiguousOrUnsupportedRequestsReturnNoLink(string query)
        {
            Assert.IsFalse(YuiTransitPlan.TryResolve(query, out var plan));
            Assert.IsNull(plan);
            Assert.IsFalse(YuiTransitPlan.TryResolveRequest(query, Now, out _));
        }

        [Test]
        public void InvalidInputDoesNotThrow()
        {
            Assert.IsFalse(YuiTransitPlan.TryResolve(new string('駅', 12000), out _));
            Assert.IsFalse(YuiTransitPlan.TryResolve("\ud800駅から小倉駅まで", out _));
        }
    }
}
