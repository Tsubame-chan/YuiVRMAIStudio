using NUnit.Framework;
using YuiPhysicalAI.UI;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiSpeechTextUtilityTests
    {
        [TestCase("17:45", "じゅうななじよんじゅうごふん")]
        [TestCase("18時17分", "じゅうはちじじゅうななふん")]
        [TestCase("14:10", "じゅうよじじゅっぷん")]
        [TestCase("19時30分", "じゅうくじさんじゅっぷん")]
        [TestCase("0:00", "れいじ")]
        [TestCase("0%", "ゼロパーセント")]
        [TestCase("一時的に二時間", "一時的に二時間")]
        public void IrodoriPronouncesTimes(string input, string expected)
            => Assert.AreEqual(expected, YuiSpeechTextUtility.IrodoriClockReading(YuiSpeechTextUtility.PrepareForSynthesis(input)));

        [Test]
        public void CleanSpeechText_RemovesRawUrls()
        {
            var cleaned = YuiSpeechTextUtility.CleanSpeechText(
                "詳細はこちらです。https://example.com/path を見てね。");

            Assert.That(cleaned, Does.Not.Contain("https://"));
            Assert.That(cleaned, Is.EqualTo("詳細はこちらです。 を見てね。"));
        }

        [Test]
        public void CleanSpeechText_RemovesDomainOnlyCitationLabels()
        {
            var cleaned = YuiSpeechTextUtility.CleanSpeechText(
                "中央区観光協会の情報です。([chuo-kanko.or.jp])");

            Assert.That(cleaned, Is.EqualTo("中央区観光協会の情報です。"));
        }

        [Test]
        public void CleanSpeechText_LeavesNormalParenthesizedText()
        {
            var cleaned = YuiSpeechTextUtility.CleanSpeechText(
                "浜町公園（中央区）で開催予定です。");

            Assert.That(cleaned, Is.EqualTo("浜町公園 中央区 で開催予定です。"));
        }

        [TestCase("茅場町から17時45分発。秋葉原で18時発に乗り換えます。", "茅場町から十七時四十五分発。秋葉原で十八時発に乗り換えます。")]
        [TestCase("１７：４５発 → １８：１７着　32分・乗換1回", "十七時四十五分発、十八時十七分着 三十二分・乗換一回")]
        [TestCase("17時45分の電車で茅場町→八潮", "十七時四十五分の電車で茅場町から八潮")]
        [TestCase("17:45→18:17", "十七時四十五分から十八時十七分")]
        [TestCase("09:05 ～ 10:00、13:00-14:30", "九時五分から十時、十三時から十四時三十分")]
        [TestCase("午後5時半〜翌朝6時。", "午後五時半から翌朝六時。")]
        [TestCase("10～12時、16時〜18時、0:00:05、24:15", "十時から十二時、十六時から十八時、零時零分五秒、二十四時十五分")]
        [TestCase("-3.5℃、最高は＋１２．０ °C。降水確率は４０％。", "マイナス三点五度、最高はプラス十二点零度。降水確率は四十パーセント。")]
        [TestCase("気温は−４℃〜−１℃、湿度は70～85%。", "気温はマイナス四度からマイナス一度、湿度は七十から八十五パーセント。")]
        [TestCase("5℃ -3℃、5℃ - 8℃、5℃（-3℃〜8℃）", "五度 マイナス三度、五度から八度、五度 マイナス三度から八度")]
        [TestCase("0度、0%、0.05パーセント、20-25°C", "零度、零パーセント、零点零五パーセント、二十から二十五度")]
        [TestCase("65型、65インチで12万円です。", "六十五型、六十五インチで十二万円です。")]
        [TestCase("価格は123,456円、￥１２，５００、¥980円、2.5万円。", "価格は十二万三千四百五十六円、一万二千五百円、九百八十円、二点五万円。")]
        [TestCase("価格は¥55,000～¥90,000です。", "価格は五万五千円から九万円です。")]
        [TestCase("百万円、1,000,000円、100,000,005円、123,456,789,012円。", "百万円、百万円、一億五円、千二百三十四億五千六百七十八万九千十二円。")]
        public void PrepareForSynthesis_ReadsJapaneseTimesAndUnits(string input, string expected)
        {
            var spoken = YuiSpeechTextUtility.PrepareForSynthesis(input, "ja-JP");
            Assert.That(spoken, Is.EqualTo(expected));
            Assert.That(YuiSpeechTextUtility.PrepareForSynthesis(spoken), Is.EqualTo(spoken));
        }

        [TestCase("おはよう。今日はいい天気だね！")]
        [TestCase("RTX 5070 Ti、KDL-55X8500C、A17:45、Ver.2.14、型番Ｘ１２３、KDL-65型、Q65型。")]
        [TestCase("番号は0120-123-456、比率は99:99、時刻未定。")]
        [TestCase("2027-01-01T17:45:00+09:00、Ａ１７：４５")]
        [TestCase("時刻は17:65、42:00、12:00:87。")]
        [TestCase("3分の2にする。4分割、5分岐。")]
        public void PrepareForSynthesis_PreservesOtherNumbersAndProse(string text)
        {
            Assert.That(YuiSpeechTextUtility.PrepareForSynthesis(text), Is.EqualTo(text));
        }

        [TestCase("en")]
        [TestCase("en-US")]
        [TestCase("EN_gb")]
        public void PrepareForSynthesis_UsesEnglishCleanupWithoutJapaneseReadings(string language)
        {
            const string text = "Yui, 17:45 → 18:30, 25°C and 30%.";
            Assert.That(YuiSpeechTextUtility.PrepareForSynthesis(text + " https://example.org/", language), Is.EqualTo(text));
        }

        [Test]
        public void PrepareForSynthesis_PreservesCleanupAndLeavesStoredTextInDigits()
        {
            const string source = "[face=happy] **Yui**の[17:45発](https://example.org/10:00)です。([example.org])";
            Assert.That(YuiSpeechTextUtility.CleanSpeechText(source), Is.EqualTo("ユイの17:45発です。"));
            Assert.That(YuiSpeechTextUtility.PrepareForSynthesis(source), Is.EqualTo("ユイの十七時四十五分発です。"));
            Assert.That(YuiSpeechTextUtility.PrepareForSynthesis("https://example.org/10:00"), Is.Empty);
            Assert.That(YuiSpeechTextUtility.PrepareForSynthesis("参考 → https://example.org/10:00"), Is.EqualTo("参考"));
            Assert.That(YuiSpeechTextUtility.PrepareForSynthesis(null), Is.Empty);
        }

        [Test]
        public void NormalizeForSpeech_PreservesQuotationsForGestureMatching()
        {
            const string raw = "彼は「17時45分でよかった」と言った。";
            Assert.That(YuiSpeechTextUtility.NormalizeForSpeech(raw), Is.EqualTo("彼は「十七時四十五分でよかった」と言った。"));
            Assert.That(YuiSpeechTextUtility.PrepareForSynthesis(raw), Does.Contain("十七時四十五分でよかった"));
        }

        [Test]
        public void SplitSpeechText_DecimalPointIsNotASentenceBoundary()
        {
            const string first = "東京駅近くのお店の食べログは3.66です。";
            CollectionAssert.AreEqual(new[] { first, "駅からすぐです。" },
                YuiSpeechTextUtility.SplitSpeechText(first + "駅からすぐです。", 100));
        }

        [TestCase("3.66点", 28)]
        [TestCase("1,280円", 29)]
        [TestCase("𠮷田さん", 29)]
        public void SplitSpeechText_MovesWholeValuePastHardLimit(string tail, int prefixLength)
        {
            var prefix = new string('あ', prefixLength);
            CollectionAssert.AreEqual(new[] { prefix, tail },
                YuiSpeechTextUtility.SplitSpeechText(prefix + tail, 30));
        }

        [Test]
        public void SplitSpeechText_LongNumberAlwaysAdvances()
        {
            var digits = new string('1', 70);
            var chunks = YuiSpeechTextUtility.SplitSpeechText(digits, 30);
            Assert.That(chunks, Has.Length.EqualTo(3));
            Assert.AreEqual(digits, string.Concat(chunks));
        }

        [Test]
        public void SplitSpeechText_CanKeepShortSentencesTogetherForSlowTts()
        {
            var chunks = YuiSpeechTextUtility.SplitSpeechText(
                "ほどほどに元気ならよかった。開発は頭も使うし、結構しんどいよね。無理しすぎないでね。少し休憩しながら進めよっか。",
                180,
                80,
                80);

            Assert.That(chunks, Has.Length.EqualTo(1));
            Assert.That(chunks[0], Does.Contain("開発は頭も使うし"));
            Assert.That(chunks[0], Does.Contain("少し休憩しながら"));
        }

    }
}
