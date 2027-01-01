using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;
using YuiPhysicalAI.Api;
using YuiPhysicalAI.LocalAI;
using static YuiPhysicalAI.UI.YuiSimpleDialog;

namespace YuiPhysicalAI.UI
{
    public sealed partial class YuiChatPanel
    {
        private enum LocalSearchSource { Off, Searx, Brave, OpenAi }
        private const string SearchProviderPref = "Yui.LocalSearch.Provider";
        private const string SearchSuggestPref = "Yui.LocalSearch.Suggest";
        private const string SearxUrlPref = "Yui.LocalSearch.SearxUrl";
        private const string SearchSourceHeading = "\n\nSources\n";
        private const int SearchQueryLimit = 400;
        private string sessionBraveKey;
        // A query-only approval must never grant access to a backend at the same URL.
        private const string QueryGrant = "Yui.LocalSearch.QueryConsent.v1";
        private static string QueryGrantId(string scope) => Hash128.Compute(scope).ToString();

        private static LocalSearchSource ReadSearchSource()
        {
            int index = PlayerPrefs.GetInt(SearchProviderPref, 0);
            return index >= 0 && index <= (int)LocalSearchSource.OpenAi ? (LocalSearchSource)index : LocalSearchSource.Off;
        }

        private async void OpenLocalSearchSettings()
        {
            try { await EditLocalSearchSettingsAsync(cancellationTokenSource.Token); }
            catch (OperationCanceledException) { }
            catch (Exception) { SetStatus(L("検索設定を保存できませんでした。", "Could not save search settings.")); }
        }

        // The existing dialog owns keyboard routing, scrolling, and the fixed close button.
        // Closing, replacing or disabling it is a cancellation, never a positive decision.
        private static async Task<bool> WaitForSearchChoiceAsync(YuiSimpleDialog dialog,
            TaskCompletionSource<bool> choice, CancellationToken token)
        {
            dialog.gameObject.AddComponent<YuiConsentDialogLifetime>().Completion = choice;
            using var registration = token.Register(() => choice.TrySetCanceled());
            try
            {
                var answer = await choice.Task;
                token.ThrowIfCancellationRequested();
                return answer;
            }
            finally { if (dialog != null && dialog.isActiveAndEnabled) dialog.Close(); }
        }

        private async Task EditLocalSearchSettingsAsync(CancellationToken token)
        {
            var selected = ReadSearchSource();
            var suggest = PlayerPrefs.GetInt(SearchSuggestPref, 0) == 1;
            var url = PlayerPrefs.GetString(SearxUrlPref, "");
            var key = sessionBraveKey ?? "";
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var dialog = OpenWorkDialog(L("外部検索の設定", "Search settings"),
                    L("検索先には検索語だけを送ります。日常検索をオンにすると、商品検索は次回から確認を省きます。",
                        "Only queries go to the search service. Enabling daily search lets product queries go directly to this provider."));
                var choice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void Option(LocalSearchSource source, string title, string detail) =>
                    dialog.AddModelChoice(title, detail, () =>
                    {
                        if (source == selected || choice.Task.IsCompleted) return;
                        selected = source;
                        choice.TrySetResult(false);
                    }, selected == source);
                Option(LocalSearchSource.Off, L("オフ", "Off"), L("選択中のAI本来の機能だけを使用", "Use only your AI’s built-in capabilities"));
                Option(LocalSearchSource.Searx, "SearXNG",
                    L("自分のサーバーを推奨。JSON出力が必要です。", "Use a server you control with JSON enabled."));
                Option(LocalSearchSource.Brave, "Brave Search",
                    L("API料金に注意。キーは終了時に破棄します。", "API charges may apply. Key held in memory until you quit."));
                Option(LocalSearchSource.OpenAi, "OpenAI API",
                    L("設定済みのキーを使用。ChatGPT月額とは別に従量課金。", "Uses your saved key. Metered separately from ChatGPT."));

                if (selected == LocalSearchSource.Searx)
                {
                    var input = dialog.AddInput(L("サーバーURL（認証情報なし）", "Server URL without credentials"), "", v => url = v, false);
                    input.characterLimit = 2048;
                    input.text = url;
                }
                if (selected == LocalSearchSource.Brave)
                {
                    var input = dialog.AddInput(L("APIキー（保存しません）", "API key (not saved)"), "", v => key = v, false);
                    input.contentType = InputField.ContentType.Password;
                    input.characterLimit = 512;
                    input.text = key;
                }
                if (selected != LocalSearchSource.Off)
                {
                    string Label(bool on) => L("日常の質問で検索", "Daily searches") + (on ? "  ·  ON" : "  ·  OFF");
                    var toggle = dialog.AddToggle(Label(suggest), suggest, v => suggest = v);
                    var label = toggle.transform.Find("Label").GetComponent<Text>();
                    toggle.onValueChanged.AddListener(value => label.text = Label(value));
                }
                dialog.AddFooterButton(L("保存", "Save"), () =>
                {
                    if (choice.Task.IsCompleted || token.IsCancellationRequested) return;
                    if (selected == LocalSearchSource.Searx)
                    {
                        try { url = YuiLocalWebProvider.NormalizeSearxUrl(url); }
                        catch (InvalidOperationException)
                        {
                            dialog.Body.text = L("認証情報やクエリを含まないHTTPSのURLを入力してください。HTTPは localhost と 127.0.0.1 のみ使えます。",
                                "Use HTTPS without credentials or a query. HTTP is allowed only on localhost and 127.0.0.1.");
                            return;
                        }
                    }
                    if (selected == LocalSearchSource.Brave && !Regex.IsMatch(key.Trim(), @"^[!-~]{1,512}$"))
                    {
                        dialog.Body.text = L("Brave Search APIキーを入力してください。", "Enter your Brave Search API key.");
                        return;
                    }
                    if (selected == LocalSearchSource.OpenAi && string.IsNullOrWhiteSpace(openAiApiKey))
                    {
                        dialog.Body.text = L("先に設定でOpenAI APIキーを登録してください。", "Add an OpenAI API key in Settings first.");
                        return;
                    }
                    choice.TrySetResult(true);
                }, true);
                dialog.FitToContent(680);
                if (await WaitForSearchChoiceAsync(dialog, choice, token)) break;
            }
            PlayerPrefs.SetInt(SearchProviderPref, (int)selected);
            PlayerPrefs.SetInt(SearchSuggestPref, selected != LocalSearchSource.Off && suggest ? 1 : 0);
            if (selected == LocalSearchSource.Searx) PlayerPrefs.SetString(SearxUrlPref, url);
            else PlayerPrefs.DeleteKey(SearxUrlPref);
            if (suggest && (selected == LocalSearchSource.Searx || selected == LocalSearchSource.Brave))
                PlayerPrefs.SetString(QueryGrant, QueryGrantId(ProductScope(selected, !IsLocalAiConversationMode())));
            else PlayerPrefs.DeleteKey(QueryGrant);
            PlayerPrefs.Save();
            ClearLookupSession();
            sessionBraveKey = selected == LocalSearchSource.Brave ? key.Trim() : null;
            SetStatus(L("検索設定を保存しました。", "Search settings saved."));
        }

        private async Task<(bool search, string query)> ConfirmSearchQueryAsync(
            string initial, LocalSearchSource source, string url, CancellationToken token, bool backend, bool product)
        {
            string scope = ProductScope(source, backend);
            bool direct = source == LocalSearchSource.OpenAi;
            // OpenAI and the PC have their own first-use gate at the transport boundary.
            if (product && (direct || PlayerPrefs.GetString(QueryGrant, "") == QueryGrantId(scope)))
                return (true, initial);
            var destination = direct ? "OpenAI API" : source == LocalSearchSource.Brave ? "Brave Search" : url;
            var detail = destination + "\n" +
                L("下の検索語を送信します。", "Only the query below is sent to the search provider.") +
                (backend ? L("質問と検索結果はPCのAIにも送ります。", "Your PC AI also receives your request and the results.") : "") +
                (product ? L("\n次回からこの送信先での商品検索は確認を省きます。", "\nSkip future product prompts for this provider.") : "");
            var dialog = OpenWorkDialog(L("検索語を確認", "Review search query"), detail);
            dialog.Body.supportRichText = false;
            var choice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            // Do not silently transmit a truncated portion of a long, possibly private message.
            var query = initial.Length <= SearchQueryLimit ? initial : "";
            var input = dialog.AddInput(L("検索語（400字まで）", "Query (up to 400 characters)"), query, v => query = v);
            input.characterLimit = SearchQueryLimit;
            var send = dialog.AddButton(product ? L("許可して検索", "Allow and search") : L("検索する", "Search"), () => choice.TrySetResult(true));
            send.interactable = !string.IsNullOrWhiteSpace(input.text);
            input.onValueChanged.AddListener(v => send.interactable = !string.IsNullOrWhiteSpace(v));
            var local = dialog.AddButton(backend ? L("キャンセル", "Cancel") : L("端末内だけで回答", "Answer on device only"), () => choice.TrySetResult(false));
            if (!backend && initial.Length == 0)
            {
                local.interactable = false;
                input.onValueChanged.AddListener(v => local.interactable = !string.IsNullOrWhiteSpace(v));
            }
            dialog.FitToContent(640);
            var search = await WaitForSearchChoiceAsync(dialog, choice, token);
            token.ThrowIfCancellationRequested();
            if (search && product && query.Trim() == initial && !secretMode &&
                source == ReadSearchSource() && scope == ProductScope(source, backend))
            {
                PlayerPrefs.SetString(QueryGrant, QueryGrantId(scope));
                PlayerPrefs.Save();
            }
            return (search, query.Trim());
        }

        private static bool SuggestLocalSearch(string message)
        {
            // Auto also covers ordinary conversation in the Direct client. Only ask
            // about requests with concrete search intent, never every Auto turn.
            var mode = YuiWebSearchPolicy.Decide(message);
            return mode == YuiWebSearchPolicy.SearchMode.Required ||
                (mode == YuiWebSearchPolicy.SearchMode.Auto && Regex.IsMatch(message,
                    @"検索して|調べて|調べたい|探して|search the web|look up|find me", RegexOptions.IgnoreCase));
        }

        private bool HasSearchSource(LocalSearchSource source) =>
            source != LocalSearchSource.Off &&
            (source != LocalSearchSource.Brave || !string.IsNullOrEmpty(sessionBraveKey)) &&
            (source != LocalSearchSource.OpenAi || !string.IsNullOrWhiteSpace(openAiApiKey)) &&
            (source != LocalSearchSource.Searx || !string.IsNullOrWhiteSpace(PlayerPrefs.GetString(SearxUrlPref, "")));

        private async Task<ChatResponse> SendSharedSearchTurnAsync(ChatRequest request, YuiAiEndpoint endpoint, YuiTransitPlan trip, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            bool backend = endpoint == YuiAiEndpoint.Backend;
            var target = backendUrl;
            var mode = conversationMode;
            int scope = toolScope;
            void VerifyScope()
            {
                token.ThrowIfCancellationRequested();
                if (!SupportsSharedSearch || toolScope != scope || request.Secret != secretMode || mode != conversationMode ||
                    (backend && target != backendUrl)) throw new OperationCanceledException();
            }
            VerifyScope();
            var command = YuiWebSearchPolicy.TryGetSearchQuery(request.Message, out var question);
            var source = ReadSearchSource();
            if (backend && source == LocalSearchSource.Off)
                return await SendChatViaRuntimeAsync(request, endpoint, token);
            if (!command && (source == LocalSearchSource.Off || PlayerPrefs.GetInt(SearchSuggestPref, 0) != 1 ||
                request.Secret || !SuggestLocalSearch(request.Message)))
                return await SendChatViaRuntimeAsync(request, endpoint, token);
            if (!command) question = request.Message;
            if (!HasSearchSource(source))
            {
                if (!command) return !backend && trip != null ? OfflineRoute(trip) : await SendChatViaRuntimeAsync(request, endpoint, token);
                await EditLocalSearchSettingsAsync(token);
                VerifyScope();
                source = ReadSearchSource();
                if (source == LocalSearchSource.Off) throw new OperationCanceledException();
            }
            var url = source == LocalSearchSource.Searx
                ? YuiLocalWebProvider.NormalizeSearxUrl(PlayerPrefs.GetString(SearxUrlPref, "")) : null;
            var key = source == LocalSearchSource.Brave ? sessionBraveKey : null;
            var productKey = !command && !request.Secret ? ProductKey(question, endpoint) : null;
            var (search, query) = await ConfirmSearchQueryAsync(question, source, url, token, backend, productKey != null);
            VerifyScope();
            if (source != ReadSearchSource() || (!search && backend)) throw new OperationCanceledException();
            if (backend)
            {
                await EnsureExternalDataPermissionAsync(target, false, token);
                VerifyScope();
            }
            if (aiRuntimeRouter == null) ConfigureAiRuntimeRouter();
            var router = aiRuntimeRouter;
            if (question.Length == 0) question = query;
            if (string.IsNullOrWhiteSpace(question)) throw new OperationCanceledException();

            var context = request.Context;
            var original = request.Message;
            try
            {
                request.Message = question;
                if (!search) return trip != null ? OfflineRoute(trip) : await router.SendLookupAsync(request, endpoint, token);
                if (query.Length == 0 || query.Length > SearchQueryLimit) throw new OperationCanceledException();
                YuiWebSearchPolicy.ValidateLookup(query, request.LanguageCode);
                SetStatus(L("検索中…", "Searching…"));
                string evidence, sources;
                if (source == LocalSearchSource.OpenAi)
                {
                    // Never reuse the character's request or the runtime router for this step.
                    var lookup = new ChatRequest { Secret = true, Message = "/search " + query, LanguageCode = request.LanguageCode };
                    var answer = await SendDirectOpenAiChatAsync(lookup, token);
                    (evidence, sources) = LocalOpenAiEvidence(answer.Text, YuiSpeechLanguage.IsEnglish(request.LanguageCode));
                }
                else
                {
                    YuiLocalWebProvider result;
                    try { result = await YuiLocalWebProvider.SearchAsync(query, url, key, token); }
                    catch (InvalidOperationException) when (!Japanese)
                    {
                        throw new InvalidOperationException(source == LocalSearchSource.Brave
                            ? "Brave Search returned no usable results. Check the API key, service limits or query."
                            : "SearXNG returned no usable results. Check the server URL, JSON support or query.");
                    }
                    evidence = result.Evidence;
                    sources = result.Sources;
                }
                token.ThrowIfCancellationRequested();
                VerifyScope();
                if (source != ReadSearchSource() || router != aiRuntimeRouter) throw new OperationCanceledException();
                var extra = context?.Extra == null ? new Dictionary<string, object>() : new Dictionary<string, object>(context.Extra);
                extra[backend ? "yui_confirmed_web_evidence" : YuiLocalAiPromptBuilder.WebEvidenceKey] = evidence;
                request.Context = new RequestContext { ScreenContext = context?.ScreenContext, VisionResultId = context?.VisionResultId, Extra = extra };
                SetStatus(backend ? L("PCのAIで回答中…", "Waiting for backend…") : L("端末内AIで回答中…", "Answering on device…"));
                var chat = await router.SendLookupAsync(request, endpoint, token);
                VerifyScope();
                token.ThrowIfCancellationRequested();
                var display = LocalSearchBody(chat.Text, YuiChatLinkUtility.Parse(sources).Links.Count);
                if (display.Length == 0) throw new InvalidOperationException(L("回答本文を取得できませんでした。", "No answer text available."));
                var speech = LocalSearchBody(ResolveSpeechText(chat), 0);
                chat.SpokenText = speech.Length > 0 ? speech : LocalSearchBody(display, 0);
                chat.Text = display + (YuiChatLinkUtility.Parse(sources).Links.Count > 0 ? sources : "");
                if (productKey != null) chat.SpokenText = YuiDailySpeech.ProductSummary(chat.SpokenText);
                if (query == question && productKey != null && productKey == ProductKey(question, endpoint))
                    SaveProduct(productKey, chat);
                return chat;
            }
            finally { request.Context = context; request.Message = original; }
        }

        private static string LocalSearchDialogueText(string text)
        {
            var index = text?.LastIndexOf(SearchSourceHeading, StringComparison.Ordinal) ?? -1;
            return index < 0 ? text : text.Substring(0, index).TrimEnd();
        }

        private static string LocalSearchBody(string text, int sourceCount)
        {
            // Only provider URLs belong in the link list. A generated URL before the
            // footer would shift all click targets. Speech never includes references.
            text = LocalSearchDialogueText(text ?? "");
            text = Regex.Replace(text, @"\[([^\]\r\n]{1,256})\]\((?:https?://|www\.)[^\s()]+\)", "$1", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"(?:https?://|www\.)[^\s<>\[\]()）】」』、。]+", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"\[((?:[A-Za-z0-9-]+\.)+[A-Za-z]{2,}(?:/[^\]\s]*)?)\]", "$1");
            return Regex.Replace(text, @"\[([1-9][0-9]?)\]", match =>
                int.Parse(match.Groups[1].Value) <= sourceCount ? match.Value : "").Trim();
        }

        private static (string evidence, string sources) LocalOpenAiEvidence(string text, bool english)
        {
            var missing = english ? "No search results available." : "検索結果を取得できませんでした。";
            text = (text ?? "").Replace("\r\n", "\n").Trim();
            var summary = LocalSearchDialogueText(text);
            var footer = text.Substring(summary.Length);
            var links = YuiChatLinkUtility.Parse(footer.Length == 0 ? summary : footer).Links;
            var feeds = new List<string>();
            foreach (var line in footer.Split('\n'))
            {
                var label = line.Trim();
                if ((label == "oai-weather" || label == "oai-finance" || label == "oai-sports") && !feeds.Contains(label))
                    feeds.Add(label);
            }
            // A completed search may have data but no clickable source (e.g. the
            // weather feed). Retain known service labels without inventing a URL.
            var feed = feeds.Count > 0 ? string.Join(" / ", feeds) : "OpenAI Web Search";
            var noUrl = feed + (english ? " (no source URL provided)" : "（参照URLの提供なし）");
            string titles = "[1] " + noUrl;
            string sources = SearchSourceHeading + noUrl;
            var entries = new JArray();
            foreach (var link in links)
                entries.Add(new JObject { ["url"] = link.Url, ["title"] = link.Label });
            if (entries.Count > 0)
            {
                try
                {
                    var pages = YuiLocalWebProvider.ParseResults(new JObject { ["results"] = entries }.ToString(), false);
                    titles = pages.Evidence;
                    sources = pages.Sources;
                    if (feeds.Count != 0) { titles += "\n" + noUrl; sources += "\n" + noUrl; }
                }
                catch (InvalidOperationException) { /* No usable HTTP links. Keep the feed label only. */ }
            }
            summary = Regex.Replace(summary,
                @"(?:\n\n)?(?:検索結果に参照先が含まれていません。|No sources were provided for this search\.)$", "");
            summary = Regex.Replace(summary, @"\[[^\]\r\n]{1,256}\]\(https?://[^\s()]+\)", "", RegexOptions.IgnoreCase);
            summary = Regex.Replace(summary, @"(?:https?://|www\.)\S+", "", RegexOptions.IgnoreCase);
            summary = Regex.Replace(summary, @"[\s\p{Cc}\p{Cf}<>]+", " ").Trim();
            if (summary.Length == 0) throw new InvalidOperationException(missing);
            var length = 1800 - titles.Length - 1;
            if (summary.Length > length) summary = summary.Substring(0, char.IsHighSurrogate(summary[length - 1]) ? length - 1 : length);
            return (titles + "\n" + summary, sources);
        }
    }
}
