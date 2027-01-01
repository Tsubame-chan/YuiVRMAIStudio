using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine.Networking;

namespace YuiPhysicalAI.Api
{
    /// <summary>One explicit search. Only the requested query leaves this device.</summary>
    public sealed class YuiLocalWebProvider
    {
        private const int MaxBytes = 512 * 1024;
        private const int MaxResults = 4;
        private const string BraveUrl = "https://api.search.brave.com/res/v1/web/search";
        private const string InvalidEndpoint = "SearXNG の接続先を確認してください。HTTP は localhost または 127.0.0.1 のみ使用できます。";
        private const string InvalidResponse = "検索結果の形式またはサイズを確認してください。";

        public string Evidence { get; }
        public string Sources { get; }

        private YuiLocalWebProvider(string evidence, string sources)
        {
            Evidence = evidence;
            Sources = sources;
        }

        public static string NormalizeSearxUrl(string value)
        {
            var url = (value ?? "").Trim();
            if (url.IndexOfAny(new[] { '@', '?', '#' }) >= 0 || !TryHttpUrl(url, out var uri))
                throw new InvalidOperationException(InvalidEndpoint);
            // Check the original authority too. System.Uri normalizes abbreviations like 127.1.
            if (uri.Scheme == Uri.UriSchemeHttp && !Regex.IsMatch(url,
                @"^http://(?:localhost|127\.0\.0\.1)(?::[0-9]+)?(?:/|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new InvalidOperationException(InvalidEndpoint);
            var endpoint = uri.AbsoluteUri.TrimEnd('/');
            return endpoint.EndsWith("/search", StringComparison.Ordinal) ? endpoint : endpoint + "/search";
        }

        private static bool TryHttpUrl(string url, out Uri uri)
        {
            uri = null;
            return !string.IsNullOrWhiteSpace(url) && url.Length <= 2048
                && !Regex.IsMatch(url, @"[\s\p{Cc}\p{Cf}\\<>`""]")
                && Uri.TryCreate(url, UriKind.Absolute, out uri)
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                && !string.IsNullOrEmpty(uri.Host) && uri.UserInfo.Length == 0 && uri.Port > 0;
        }

        public static async Task<YuiLocalWebProvider> SearchAsync(
            string query, string searxUrl, string braveKey, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            query = (query ?? "").Trim();
            if (query.Length == 0 || query.Length > 400)
                throw new InvalidOperationException("検索語は 1～400 文字にしてください。");
            var brave = !string.IsNullOrWhiteSpace(braveKey);
            if (brave && (braveKey.Length > 512 || Regex.IsMatch(braveKey, @"[^!-~]")))
                throw new InvalidOperationException("Brave Search のキーを確認してください。");
            var endpoint = brave ? BraveUrl : NormalizeSearxUrl(searxUrl);
            string json;
            try
            {
                // Both services support POST. Keep the query out of the URL and disable
                // redirects so an endpoint cannot forward it or the subscription token.
                var payload = brave
                    ? JsonConvert.SerializeObject(new { q = query, count = YuiDailyLookup.Classify(query) == YuiDailyLookup.Kind.Product ? 10 : MaxResults, text_decorations = false })
                    : "q=" + Uri.EscapeDataString(query) + "&format=json";
                using (var http = new UnityWebRequest(endpoint, UnityWebRequest.kHttpVerbPOST))
                {
                    http.timeout = 12;
                    http.redirectLimit = 0;
                    http.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(payload));
                    var response = new BoundedJson();
                    http.downloadHandler = response;
                    http.SetRequestHeader("Accept", "application/json");
                    http.SetRequestHeader("Content-Type", brave ? "application/json" : "application/x-www-form-urlencoded");
                    if (brave) http.SetRequestHeader("X-Subscription-Token", braveKey);
                    var operation = http.SendWebRequest();
                    while (!operation.isDone)
                    {
                        if (token.IsCancellationRequested)
                        {
                            http.Abort();
                            token.ThrowIfCancellationRequested();
                        }
                        await Task.Yield();
                    }
                    token.ThrowIfCancellationRequested();
                    if (http.result != UnityWebRequest.Result.Success || http.responseCode != 200)
                        throw new InvalidOperationException();
                    json = response.Read();
                }
            }
            catch (Exception)
            {
                // Unity exceptions may contain the request URL. Do not propagate their details.
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException(brave
                    ? "Brave Search に接続できません。キー・利用制限・通信を確認してください。"
                    : "SearXNG に接続できません。接続先・JSON 形式の許可・通信を確認してください。");
            }
            token.ThrowIfCancellationRequested();
            return ParseResults(json, brave, query);
        }

        private sealed class BoundedJson : DownloadHandlerScript
        {
            private readonly byte[] buffer = new byte[MaxBytes];
            private int length;
            public BoundedJson() : base(new byte[16384]) { }
            protected override bool ReceiveData(byte[] data, int size)
            {
                if (size == 0) return true;
                if (data == null || size < 0 || size > data.Length || size > MaxBytes - length) return false;
                Buffer.BlockCopy(data, 0, buffer, length, size);
                length += size;
                return true;
            }
            public string Read() => new UTF8Encoding(false, true).GetString(buffer, 0, length);
        }

        public static YuiLocalWebProvider ParseResults(string json, bool brave, string query = null)
        {
            if (string.IsNullOrEmpty(json) || json.Length > MaxBytes || Encoding.UTF8.GetByteCount(json) > MaxBytes)
                throw new InvalidOperationException(InvalidResponse);
            JObject root;
            try { root = JObject.Parse(json); }
            catch (JsonException) { throw new InvalidOperationException(InvalidResponse); }
            var entries = (brave ? root["web"] as JObject : root)?["results"] as JArray;
            if (entries == null) throw new InvalidOperationException(InvalidResponse);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var evidence = new StringBuilder();
            var sources = new StringBuilder("\n\nSources");
            foreach (var entry in YuiDailyLookup.Rank(entries, query, brave))
            {
                if (!(entry is JObject row) || !TryHttpUrl(Field(row, "url"), out var uri)) continue;
                var title = PlainText(Field(row, "title"), 96);
                if (title.Length == 0) continue;
                var url = uri.AbsoluteUri.Replace("(", "%28").Replace(")", "%29");
                if (!seen.Add(url)) continue;
                var snippet = PlainText(Field(row, brave ? "description" : "content"), 340);
                if (evidence.Length > 0) evidence.Append('\n');
                evidence.Append('[').Append(seen.Count).Append("] ").Append(title);
                if (snippet.Length > 0) evidence.Append(" — ").Append(snippet);
                sources.Append("\n[").Append(title).Append("](").Append(url).Append(')');
                if (seen.Count == MaxResults) break;
            }
            if (seen.Count == 0) throw new InvalidOperationException("参照できる検索結果がありませんでした。");
            return new YuiLocalWebProvider(evidence.ToString(), sources.ToString());
        }

        private static string Field(JObject row, string key) =>
            row[key]?.Type == JTokenType.String ? (string)row[key] : "";

        private static string PlainText(string value, int limit)
        {
            // A result must not insert chat template tokens, additional citations or Markdown links.
            var text = WebUtility.HtmlDecode(value.Length > 2048 ? value.Substring(0, 2048) : value);
            text = Regex.Replace(text, @"<[^>]{0,160}>", " ");
            text = Regex.Replace(text, @"(?:https?://|www\.)\S+", " ", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"[\s\p{Cc}\p{Cf}\\<>`]+", " ").Trim().Replace('[', '［').Replace(']', '］');
            if (text.Length <= limit) return text;
            return text.Substring(0, char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit);
        }
    }
}
