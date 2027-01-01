using NUnit.Framework;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiDailySpeechTests
    {
        const string Route = "08:35発 → 09:10着　35分・乗換1回\n08:35 甲 → 08:42 乙\n　青線・北行\n乗換 8分（徒歩を含む）\n08:50 乙 → 09:10 丙\n　赤線・南行";
        const string Footer = "\n\nSources\n[出典](https://example.org)";
        [Test]
        public void OldAndNewRouteReplaySpeakSameSchedule()
        {
            var legacy = YuiDailySpeech.ForReplay(Route + "\n2027年2月3日の予定（日本時間）\nTransit（非公式）・運行は各社で要確認" + Footer);
            Assert.AreEqual(legacy, YuiDailySpeech.ForReplay("2月3日　" + Route));
            StringAssert.Contains("2月3日", legacy);
            StringAssert.Contains("甲から08:35", legacy);
            StringAssert.Contains("乙で乗り換え", legacy);
            StringAssert.Contains("丙には09:10", legacy);
            StringAssert.DoesNotContain("日本時間", legacy);
            StringAssert.DoesNotContain("Transit", legacy);
            StringAssert.DoesNotContain("Sources", legacy);
        }

        [Test]
        public void DirectOvernightTripKeepsWalkingAndDayBoundary()
        {
            var speech = YuiDailySpeech.ForReplay("3月5日　23:55発 → 翌日00:13着　18分・乗換0回\n甲駅内　徒歩2分\n23:57 甲 → 翌日00:11 乙\n　青線\n乙 → 丙　徒歩2分");
            StringAssert.Contains("23:55に徒歩で出発", speech);
            StringAssert.Contains("甲から23:57", speech);
            StringAssert.Contains("丙には翌日00:13", speech);
        }

        [Test]
        public void ForecastUsesActualDateAndOmitsAttribution()
        {
            var forecast = "東京都　3月1日（明日）\n東京地方　曇り\n降水確率　0〜6時 30%\n2027/2/28 17:00発表（日本時間）\n気象庁「府県天気予報」をYuiが抜粋・整形";
            var speech = YuiDailySpeech.ForReplay((forecast + Footer).Replace("\n", "\r\n"));
            Assert.AreEqual("3月1日の東京地方は曇り。降水確率は30%です。", speech);
        }

        [TestCase("千代田区", "17時以降 晴れ　所により　夕方　雨", "千代田区は17時以降、晴れ、所により夕方雨")]
        [TestCase("東京都", "東京地方　曇り　時々　晴れ", "東京地方は曇り時々晴れ")]
        [TestCase("この地域の予報", "晴れ　のち　雨", "この地域は晴れのち雨")]
        public void ForecastKeepsConditionsSeparatedByWideSpaces(string title, string detail, string expected)
        {
            var body = title + "　1月1日（今日）\n" + detail + "\n降水確率　0%";
            Assert.AreEqual("今日の" + expected + "。降水確率は0%です。", YuiDailySpeech.Forecast(body, true));
            Assert.AreEqual("1月1日の" + expected + "。降水確率は0%です。", YuiDailySpeech.ForReplay(body));
        }

        [Test]
        public void WeatherSummaryDoesNotReadOutEveryTimeSlot()
        {
            var result = YuiDailySpeech.ForReplay("東京　1月2日（明日）\n晴れ\n降水確率　0〜6時 0%、6〜12時 20%、12〜18時 10%");
            Assert.AreEqual("1月2日の東京は晴れ。降水確率は最大20%です。", result);
        }

        [TestCase("晴れ。[1]\n\nSources\nexample", "晴れ。")]
        [TestCase("本文\n\n検索結果に参照先が含まれていません。", "本文")]
        [TestCase("Hello\n\nNo sources were provided for this search.", "Hello")]
        [TestCase("日本時間17:45についてです。[1]", "日本時間17:45についてです。[1]")]
        [TestCase("Source code and Sources\nare different.", "Source code and Sources\nare different.")]
        [TestCase(null, "")]
        public void OtherMessagesOnlyLoseGeneratedFooters(string raw, string expected)
        {
            Assert.AreEqual(expected, YuiDailySpeech.ForReplay(raw));
        }
    }
}
