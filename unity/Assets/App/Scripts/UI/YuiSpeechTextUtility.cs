using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace YuiPhysicalAI.UI
{
    public static class YuiSpeechTextUtility
    {
        public static string[] SplitSpeechText(string text, int maxCharacters)
        {
            return SplitSpeechText(text, maxCharacters, 12, 24);
        }

        public static string[] SplitSpeechText(
            string text,
            int maxCharacters,
            int firstBoundaryMinCharacters,
            int nextBoundaryMinCharacters)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return Array.Empty<string>();
            }

            maxCharacters = Mathf.Max(30, maxCharacters);
            firstBoundaryMinCharacters = Mathf.Clamp(firstBoundaryMinCharacters, 1, maxCharacters);
            nextBoundaryMinCharacters = Mathf.Clamp(nextBoundaryMinCharacters, 1, maxCharacters);
            var normalized = Regex.Replace(text.Trim(), @"\s+", " ");
            var chunks = new List<string>();
            var start = 0;
            while (start < normalized.Length)
            {
                var minBoundaryLength = chunks.Count == 0 ? firstBoundaryMinCharacters : nextBoundaryMinCharacters;
                var limit = start + Math.Min(maxCharacters, normalized.Length - start);
                var end = limit;
                for (var i = start + minBoundaryLength - 1; i < limit; ++i)
                {
                    if (!IsSpeechBoundary(normalized[i]) || IsNumberPart(normalized, i)) continue;
                    end = i + 1;
                    break;
                }

                // A hard limit may fall inside a UTF-16 pair or a rating such as 3.66.
                // Move the complete value to the next clip if it fits there.
                if (end < normalized.Length && char.IsSurrogatePair(normalized, end - 1)) --end;
                else if (end < normalized.Length && IsNumberPart(normalized, end))
                {
                    var number = end;
                    while (number > start && IsNumberPart(normalized, number - 1)) --number;
                    if (number > start) end = number;
                }
                var chunk = normalized.Substring(start, end - start).Trim();
                if (chunk.Length > 0) chunks.Add(chunk);
                start = end;
            }

            return chunks.ToArray();
        }

        private static bool IsNumberPart(string text, int i) =>
            char.IsDigit(text[i]) || ((text[i] == '.' || text[i] == ',') &&
                i > 0 && i + 1 < text.Length && char.IsDigit(text[i - 1]) && char.IsDigit(text[i + 1]));

        public static string CleanDisplayText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            var cleaned = CleanMarkup(text);
            return Regex.Replace(cleaned, @"[ \t]{2,}", " ").Trim();
        }

        public static string CleanSpeechText(string text,string languageCode="ja")
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            var cleaned = Regex.Replace(
                text,
                @"\[([^\]]+)\]\((?:https?://|www\.)[^\s)]+\)",
                "$1",
                RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(
                cleaned,
                @"(?:https?://|www\.)[^\s　)）】」』]+",
                "",
                RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(
                cleaned,
                @"\(\s*\[?\s*(?:[A-Za-z0-9-]+\.)+[A-Za-z]{2,}(?:/[^\]\s)）]*)?\s*\]?\s*\)",
                "",
                RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(
                cleaned,
                @"\[?\s*(?:[A-Za-z0-9-]+\.)+[A-Za-z]{2,}(?:/[^\]\s)）]*)?\s*\]?",
                "",
                RegexOptions.IgnoreCase);
            cleaned = CleanMarkup(cleaned);
            // A leading minus before a digit is part of the value, not a bullet.
            cleaned = Regex.Replace(cleaned, @"^(?:[\s・*]|-(?![0-9０-９]))+", "", RegexOptions.Multiline);
            cleaned = Regex.Replace(cleaned, @"[【】「」『』（）()]", " ");
            cleaned = Regex.Replace(cleaned, @"\s+", " ");
            if(!YuiPhysicalAI.LocalAI.YuiSpeechLanguage.IsEnglish(languageCode))cleaned = NormalizeCharacterNameForSpeech(cleaned);
            return cleaned.Trim();
        }

        // Use only at playback, before chunking. Keep the display, stored reply and LLM context intact.
        public static string PrepareForSynthesis(string text, string languageCode = "ja")
        {
            return NormalizeForSpeech(CleanSpeechText(text, languageCode), languageCode);
        }

        // The gesture planner needs a matching copy with quotation marks still present.
        public static string NormalizeForSpeech(string text, string languageCode = "ja")
        {
            if (string.IsNullOrEmpty(text) || YuiPhysicalAI.LocalAI.YuiSpeechLanguage.IsEnglish(languageCode))
                return text ?? string.Empty;

            var spoken = Clock.Replace(text, ReadClock);
            // "5℃ -3℃" is a list containing a negative value. "5℃ - 8℃" is a range.
            spoken = Regex.Replace(spoken,
                @"(?<=時半|時間|時|分|秒|℃|度|°C|円|％|%|パーセント)(?: *[~〜～–] *|[-－−] *| +[-－−] +)" +
                @"(?=(?:午前|午後|翌日|翌朝)?[-−－+＋￥¥]?[0-9０-９零一二三四五六七八九十])", "から");
            spoken = Quantity.Replace(spoken, ReadQuantity);
            spoken = Regex.Replace(spoken, @"(?<=円) *[~〜～–-] *(?=[零一二三四五六七八九十百千])", "から");
            spoken = Regex.Replace(spoken, @"^(?:→|⇒|->) *| *(?:→|⇒|->) *$", "");
            spoken = Regex.Replace(spoken, @"(?<=発) *(?:→|⇒|->) *", "、");
            return Regex.Replace(spoken, @" *(?:→|⇒|->) *", "から").Trim();
        }

        // Irodori can misread adjacent kanji counters (e.g. 十七時四十五分).
        // Spell out only validated clock expressions, before splitting into speech clips.
        private static readonly string[] Hours = {
            "れいじ","いちじ","にじ","さんじ","よじ","ごじ","ろくじ","ななじ","はちじ","くじ",
            "じゅうじ","じゅういちじ","じゅうにじ","じゅうさんじ","じゅうよじ","じゅうごじ",
            "じゅうろくじ","じゅうななじ","じゅうはちじ","じゅうくじ","にじゅうじ",
            "にじゅういちじ","にじゅうにじ","にじゅうさんじ","にじゅうよじ","にじゅうごじ",
            "にじゅうろくじ","にじゅうななじ","にじゅうはちじ","にじゅうくじ"
        };
        private static readonly string[] Tens = { "", "じゅう", "にじゅう", "さんじゅう", "よんじゅう", "ごじゅう" };
        private static readonly string[] Minutes = {
            "","いっぷん","にふん","さんぷん","よんぷん","ごふん","ろっぷん","ななふん","はっぷん","きゅうふん"
        };

        private static int ClockNumber(string value)
        {
            const string digits = "零一二三四五六七八九";
            int ten = value.IndexOf('十');
            if (ten < 0) return value.Length == 1 ? digits.IndexOf(value[0]) : -1;
            if (ten > 1 || value.Length > ten + 2 || value.LastIndexOf('十') != ten) return -1;
            int tens = ten == 0 ? 1 : digits.IndexOf(value[0]);
            return tens * 10 + (value.Length == ten + 1 ? 0 : digits.IndexOf(value[ten + 1]));
        }

        public static string IrodoriClockReading(string normalized)
        {
            if (string.IsNullOrEmpty(normalized)) return normalized;
            var spoken = Regex.Replace(normalized,
                @"(?<![零一二三四五六七八九十百千])([零一二三四五六七八九十]{1,3})時(?!間|代|点|的|限|期|停止|保存|退避|中断|帰国|預かり|利用|保管)(?:([零一二三四五六七八九十]{1,3})分)?", match =>
                {
                    var h = ClockNumber(match.Groups[1].Value);
                    var m = match.Groups[2].Success ? ClockNumber(match.Groups[2].Value) : 0;
                    if (h < 0 || h >= Hours.Length || m < 0 || m > 59) return match.Value;
                    if (m == 0) return Hours[h];
                    var prefix = Tens[m / 10];
                    return Hours[h] + (m % 10 == 0 ? prefix.TrimEnd('う') + "っぷん" : prefix + Minutes[m % 10]);
                });
            return Regex.Replace(spoken, @"(?<![零一二三四五六七八九十百千点])零パーセント", "ゼロパーセント");
        }

        // Only convert clocks and explicit units. Do not expand model numbers, versions or arbitrary digits.
        private const string NumberStart = @"(?<![A-Za-zＡ-Ｚａ-ｚ0-9０-９_])(?<![0-9０-９][.,:．，：])(?<![A-Za-zＡ-Ｚａ-ｚ][-－+＋])";
        private const string Number = @"[-−－+＋]?(?:[0-9０-９]{1,3}(?:[,，][0-9０-９]{3}){1,3}|[0-9０-９]{1,12})(?:[.．][0-9０-９]{1,6})?";
        private static readonly Regex Clock = new Regex(NumberStart +
            @"(?<!T[0-9]{2}:[0-9]{2}(?::[0-9]{2})?[+-])[0-9０-９]{1,2}[:：][0-9０-９]{2}(?:[:：][0-9０-９]{2})?(?![0-9０-９A-Za-zＡ-Ｚａ-ｚ_:：])");
        private static readonly Regex Quantity = new Regex(NumberStart +
            @"(?:[¥￥] *(?<value>" + Number + @")(?: *円)?(?![0-9０-９A-Za-z]|[.,．，][0-9０-９])|" +
            @"(?:(?<low>" + Number + @") *[-－~〜～–] *)?(?<value>" + Number +
            @") *(?<unit>℃|° *[CcＣ]|度|[%％]|パーセント|[万億]?円|時間|時|分(?!の[0-9０-９]|割|岐)|秒|回|番線|インチ|型(?!番|式|[A-Za-z0-9])))");

        private static string ReadClock(Match match)
        {
            var parts = match.Value.Normalize(NormalizationForm.FormKC).Split(':');
            int hour = int.Parse(parts[0]), minute = int.Parse(parts[1]);
            int second = parts.Length == 3 ? int.Parse(parts[2]) : 0;
            // Railway timetables sometimes continue beyond midnight, e.g. 24:15.
            if (hour > 29 || minute > 59 || second > 59) return match.Value;
            return ReadNumber(parts[0]) + "時"
                + (minute != 0 || second != 0 ? ReadNumber(parts[1]) + "分" : "")
                + (second != 0 ? ReadNumber(parts[2]) + "秒" : "");
        }

        private static string ReadQuantity(Match match)
        {
            var unit = match.Groups["unit"].Value;
            if (unit == "") unit = "円";
            else if (unit == "℃" || unit.StartsWith("°", StringComparison.Ordinal)) unit = "度";
            else if (unit == "%" || unit == "％") unit = "パーセント";
            string low = match.Groups["low"].Value;
            string range = low == "" ? "" : ReadNumber(low) + (unit == "時" ? "時から" : "から");
            return range + ReadNumber(match.Groups["value"].Value) + unit;
        }

        private static string ReadNumber(string raw)
        {
            const string digits = "零一二三四五六七八九";
            var value = raw.Normalize(NormalizationForm.FormKC).Replace(",", "");
            var result = new StringBuilder();
            if (value[0] == '-' || value[0] == '−' || value[0] == '+')
            {
                result.Append(value[0] == '+' ? "プラス" : "マイナス");
                value = value.Substring(1);
            }
            var parts = value.Split('.');
            var whole = parts[0].TrimStart('0');
            if (whole.Length == 0) result.Append('零');
            bool hasGroup = false;
            for (int i = 0; i < whole.Length; i++)
            {
                int digit = whole[i] - '0', place = whole.Length - i - 1;
                if (digit > 0)
                {
                    hasGroup = true;
                    if (digit != 1 || place % 4 == 0) result.Append(digits[digit]);
                    if (place % 4 != 0) result.Append(" 十百千"[place % 4]);
                }
                if (place % 4 == 0 && hasGroup)
                {
                    if (place > 0) result.Append(" 万億"[place / 4]);
                    hasGroup = false;
                }
            }
            if (parts.Length == 2)
            {
                result.Append('点');
                foreach (char c in parts[1]) result.Append(digits[c - '0']);
            }
            return result.ToString();
        }

        private static bool IsSpeechBoundary(char character)
        {
            return character == '。'
                || character == '！'
                || character == '？'
                || character == '\n'
                || character == '.'
                || character == '!'
                || character == '?';
        }

        private static string CleanMarkup(string text)
        {
            var cleaned = Regex.Replace(
                text,
                @"\[[^\]]*(?:face|anim)\s*[:=][^\]]*\]",
                "",
                RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(cleaned, @"\*\*(.+?)\*\*", "$1");
            cleaned = Regex.Replace(cleaned, @"__(.+?)__", "$1");
            cleaned = Regex.Replace(cleaned, @"`([^`]+)`", "$1");
            cleaned = Regex.Replace(cleaned, @"^\s*[-*]\s+", "", RegexOptions.Multiline);
            return cleaned;
        }

        private static string NormalizeCharacterNameForSpeech(string text)
        {
            return Regex.Replace(
                text,
                @"(?<![A-Za-z])Yui(?![A-Za-z])",
                "ユイ",
                RegexOptions.IgnoreCase);
        }
    }
}
