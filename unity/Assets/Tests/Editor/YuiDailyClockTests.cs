using System;
using System.Threading;
using NUnit.Framework;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public class YuiDailyClockTests
    {
        // New Year's Eve in UTC. It is already Friday morning in Japan.
        private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 31, 23, 5, 58, TimeSpan.Zero);
        private const string Date = "今日は1月1日です。";
        private const string DateTimeReply = "今日は1月1日、今は8時5分です。";
        private const string Clock = "今は8時5分です。";

        [TestCase("今日の日付と、今の時刻を教えて", DateTimeReply)]
        [TestCase("今日は何年何月何日？", "今日は2027年1月1日です。")]
        [TestCase("今日は何年何月何日何曜日？", "今日は2027年1月1日、金曜日です。")]
        [TestCase("今日は何日", Date)]
        [TestCase("今何時", Clock)]
        [TestCase("今何時？", Clock)]
        [TestCase("今日は何曜日？", "今日は金曜日です。")]
        [TestCase("今の日本時間は？", "今は8時5分です。")]
        [TestCase("日本時間で、今日の日付と曜日と現在時刻を教えてください。", "今日は1月1日、金曜日、今は8時5分です。")]
        [TestCase("今、日本時間で何時？", "今は8時5分です。")]
        [TestCase("ねえ、今は何時何分ですか？", Clock)]
        [TestCase("すみません、 本日の年月日を教えてください！", "今日は2027年1月1日です。")]
        [TestCase("今日は何月何日何曜日？", "今日は1月1日、金曜日です。")]
        [TestCase("今の時間と曜日は？", "今日は金曜日、" + Clock)]
        [TestCase("現在日時", DateTimeReply)]
        [TestCase("今日は何月何日ですか？　今何時ですか？", DateTimeReply)]
        [TestCase("日付と時間を教えて", DateTimeReply)]
        [TestCase("日本時間は？", "今は8時5分です。")]
        public void AnswersOnlyRequestedFieldsInJapanTime(string message, string expected)
        {
            Assert.IsTrue(YuiDailyClock.Matches(message));
            Assert.IsTrue(YuiDailyClock.TryAnswer(message, Now, out var display, out var speech));
            Assert.AreEqual(expected, display);
            Assert.AreEqual(expected, speech);
        }

        [Test]
        public void WholeHourOmitsZeroMinutesAndSeconds()
        {
            Assert.IsTrue(YuiDailyClock.TryAnswer("今何時", Now.AddMinutes(-5), out var display, out var speech));
            Assert.AreEqual("今は8時です。", display);
            Assert.AreEqual(display, speech);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("今")]
        [TestCase("明日は何曜日？")]
        [TestCase("昨日の日付は？")]
        [TestCase("今日は祝日？")]
        [TestCase("今日の日付と天気を教えて")]
        [TestCase("今日の天気と今の時刻は？")]
        [TestCase("今何時？それと乗換案内もお願い")]
        [TestCase("日本時間とニューヨーク時間を教えて")]
        [TestCase("今のアメリカの時刻を教えて")]
        [TestCase("今から何分？")]
        [TestCase("今何時に出ればいい？")]
        [TestCase("今何時？を英語にして")]
        [TestCase("/search 今日の日付")]
        public void MixedAndUnsupportedQuestionsContinueToChat(string message)
        {
            Assert.IsFalse(YuiDailyClock.Matches(message));
            Assert.IsFalse(YuiDailyClock.TryAnswer(message, Now, out var display, out var speech));
            Assert.IsNull(display);
            Assert.IsNull(speech);
        }

        private const string Valid = "{\"unix\":1798793386,\"unix_ms\":1798793386378}";
        private static readonly DateTimeOffset Header = new DateTimeOffset(2027, 1, 1, 8, 49, 46, TimeSpan.Zero);

        [Test]
        public void WebTimeIsIndependentOfDeviceTime()
        {
            var value = YuiDailyClock.ReadUtc(Valid, Header, null);
            Assert.AreEqual(Header.AddMilliseconds(378), value);
            Assert.IsTrue(YuiDailyClock.TryAnswer("今何時？", value.Value, out var display, out _));
            Assert.AreEqual("今は17時49分です。", display);
            Assert.IsFalse(YuiDailyClock.TryAnswer("今何時？", default, out _, out _));
        }

        [Test]
        public void MissingDateStaleCacheOrConflictingClocksReturnNoTime()
        {
            Assert.IsNull(YuiDailyClock.ReadUtc(Valid, null, null));
            Assert.IsNull(YuiDailyClock.ReadUtc(Valid, Header, TimeSpan.FromSeconds(30)));
            Assert.IsNull(YuiDailyClock.ReadUtc(Valid, Header.AddMinutes(5), TimeSpan.Zero));
        }

        [TestCase(null)]
        [TestCase("<html>offline</html>")]
        [TestCase("{}")]
        [TestCase("{\"unix\":1798793385,\"unix_ms\":1798793386378}")]
        [TestCase("{\"unix\":1798793386,\"unix_ms\":\"1798793386378\"}")]
        [TestCase("{\"unix\":1798793386,\"unix_ms\":0,\"unix_ms\":1798793386378}")]
        [TestCase("{\"unix\":1798793386,\"unix_ms\":9999999999999999999999999}")]
        public void InvalidSamplesReturnNoTime(string body)
        {
            Assert.IsNull(YuiDailyClock.ReadUtc(body, Header, null));
        }

        [Test]
        public void PreCancelledCallDoesNotFetch()
        {
            Assert.Catch<OperationCanceledException>(() =>
                YuiDailyClock.FetchAsync(new CancellationToken(true)).GetAwaiter().GetResult());
        }
    }
}
