using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using YuiPhysicalAI.Api;
using YuiPhysicalAI.LocalAI;
using static YuiPhysicalAI.UI.YuiSimpleDialog;

namespace YuiPhysicalAI.UI
{
    public sealed partial class YuiChatPanel
    {
        private readonly YuiDailyContext dailyContext = new();
        private void ClearDailyContext()
        {
            dailyContext.Clear();
            research = null;
        }

        private bool SupportsSharedSearch => !IsRealtimeConversationMode() &&
            !IsDirectOpenAiConversationMode();

        private static ChatResponse DailyReply(string text, string speech, bool top = false) => new ChatResponse {
            Text = text, SpokenText = speech, ShouldTts = true, ShowBeginning = top, VoiceStyle = "normal",
            Face = "Neutral", Animation = "idle_normal"
        };

        private void SaveProduct(string key, ChatResponse reply)
        {
            if (reply.Text != null && reply.Text.Contains(SearchSourceHeading) &&
                YuiChatLinkUtility.Parse(reply.Text).Links.Count > 0)
                products.Put(key, DailyReply(reply.Text, reply.SpokenText), DateTimeOffset.UtcNow);
        }

        private async Task<ChatResponse> SendForecastAsync(YuiJapanForecast forecast, CancellationToken token)
        {
            int scope = toolScope;
            var now = DateTimeOffset.UtcNow;
            var key = forecast.CacheKey(now);
            var bulletin = forecasts.Get(key, now);
            if (bulletin == null)
            {
                await ConfirmDailyServiceAsync(ForecastConsent, "天気予報 · 気象庁（無料）",
                    forecast.Area + "\n\n予報区のコードだけを送ります。会話や現在地は送りません。",
                    "地域の予報を取得", false, false, scope, token);
                bulletin = await forecast.FetchBulletinAsync(token);
            }
            token.ThrowIfCancellationRequested();
            if (scope != toolScope || secretMode) throw new OperationCanceledException();
            if (bulletin == null) return DailyReply("天気予報を取得できませんでした。", "天気予報を取得できませんでした。");
            var received = DateTimeOffset.UtcNow;
            var raw = forecast.Format(bulletin, received);
            if (!raw.Contains("降水確率")) return DailyReply(raw, raw);
            dailyContext.Remember(received, forecast: forecast);
            if (!raw.Contains("天気未確認") && forecasts.Get(key, received) == null && forecast.CacheKey(received) == key)
                forecasts.Put(key, bulletin, received);
            return DailyReply(raw, YuiDailySpeech.Forecast(raw, true));
        }

        // Resolve these once, before PC discovery or loading the user's memory.
        // A dedicated answer never needs the chat model, even in Auto.
        private YuiDailyQuery PlanDedicatedLookup(string message)
        {
            if (!Japanese || secretMode || IsRealtimeConversationMode() || pendingDocument != null ||
                pendingVisionImageAttachment.HasImage || string.IsNullOrWhiteSpace(message) || message.Length > 512 ||
                YuiWebSearchPolicy.TryGetSearchQuery(message, out _)) return null;
            var query = dailyContext.Resolve(message, DateTimeOffset.UtcNow);
            return query.Clock || query.Trip != null || query.Forecast != null ||
                query.AskWeatherDay != null || query.DeviceWeatherDay != null ? query : null;
        }

        private async Task<ChatResponse> SendDailyOrChatAsync(ChatRequest request, YuiAiEndpoint endpoint, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var message = request.Message ?? "";
            bool command = YuiWebSearchPolicy.TryGetSearchQuery(message, out var query);
            if (!command) query = message;
            bool plain = !pendingVisionImageAttachment.HasImage && !IsRealtimeConversationMode();
            bool eligible = plain && Japanese && !command && !request.Secret && query.Length <= 512
                && YuiWebSearchPolicy.Decide(query) != YuiWebSearchPolicy.SearchMode.Off;
            int scope = toolScope;
            var lookup = request.DedicatedLookup ?? (eligible ? dailyContext.Resolve(query, DateTimeOffset.UtcNow) : new YuiDailyQuery());
            dailyContext.Clear();
            bool researchEligible = eligible && endpoint == YuiAiEndpoint.DirectOpenAi && IsDirectOpenAiConversationMode();
            var followUp = PrepareResearch(request, researchEligible, lookup, ref query);
            if (lookup.Clock)
            {
                var instant = await YuiDailyClock.FetchAsync(token);
                token.ThrowIfCancellationRequested();
                if (scope != toolScope || secretMode) throw new OperationCanceledException();
                if (instant.HasValue && YuiDailyClock.TryAnswer(query, instant.Value, out var display, out var speech))
                    return DailyReply(display, speech);
                const string error = "ネットで現在の日時を確認できませんでした。";
                return DailyReply(error, error);
            }
            if (lookup.DeviceWeatherDay != null)
            {
                var place = await YuiDevicePlace.GetAsync(token);
                token.ThrowIfCancellationRequested();
                if (scope != toolScope || secretMode) throw new OperationCanceledException();
                if (YuiJapanForecast.TryForDevice(place, lookup.DeviceWeatherDay, out var localForecast))
                    return await SendForecastAsync(localForecast, token);
                dailyContext.Remember(DateTimeOffset.UtcNow, awaitingPlace: lookup.DeviceWeatherDay);
                const string missing = "現在地の予報区を確認できません。市区町村名を教えてください。";
                return DailyReply(missing, missing);
            }
            if (lookup.AskWeatherDay != null)
            {
                dailyContext.Remember(DateTimeOffset.UtcNow, awaitingPlace: lookup.AskWeatherDay);
                const string ask = "どの地域の予報を確認しましょうか？ 市区町村名を教えてください。";
                return DailyReply(ask, ask);
            }
            if (lookup.Forecast != null) return await SendForecastAsync(lookup.Forecast, token);
            if (lookup.Trip != null) return await SendTransitAsync(lookup.Trip, token);

            if (lookup.Kind == YuiDailyLookup.Kind.Dining && endpoint == YuiAiEndpoint.DirectOpenAi &&
                (query.Contains("営業中") || query.Contains("開いて")) && query.Contains("食べログ"))
            {
                request.VerifiedLocalTime = await YuiDailyClock.FetchAsync(token);
                token.ThrowIfCancellationRequested();
                if (scope != toolScope || secretMode) throw new OperationCanceledException();
                if (!request.VerifiedLocalTime.HasValue)
                {
                    const string unsure = "時刻を確認できず、営業中のお店を絞れませんでした。";
                    return DailyReply(unsure, unsure);
                }
            }
            var product = !followUp && lookup.Kind == YuiDailyLookup.Kind.Product ? ProductKey(message, endpoint) : null;
            if (product != null && products.Get(product, DateTimeOffset.UtcNow) is ChatResponse saved)
            {
                if (researchEligible) RememberResearch(request, query, saved, scope, token);
                return DailyReply(saved.Text, saved.SpokenText, true);
            }
            YuiTransitPlan trip = null;
            if (plain && Japanese && YuiWebSearchPolicy.Decide(query) != YuiWebSearchPolicy.SearchMode.Off)
                YuiTransitPlan.TryResolve(query, out trip);

            // A plain route lookup still has a useful on-device result when web
            // search is not enabled. Never feed an unverified schedule to speech.
            bool localOnly = endpoint == YuiAiEndpoint.Local && !command &&
                (request.Secret || ReadSearchSource()==LocalSearchSource.Off ||
                 PlayerPrefs.GetInt(SearchSuggestPref, 0) != 1 || !SuggestLocalSearch(message));
            if (trip != null && localOnly) return OfflineRoute(trip);

            ChatResponse reply;
            try
            {
                // Bind an advertised OpenAI lookup to its chosen destination. A stale
                // chat preference must not turn a required lookup into an offline answer.
                if (plain && endpoint == YuiAiEndpoint.DirectOpenAi && IsDirectOpenAiConversationMode() &&
                    (command || lookup.Kind != YuiDailyLookup.Kind.Other))
                    reply = await SendDirectOpenAiChatAsync(request, token);
                else if (plain && (endpoint == YuiAiEndpoint.Backend || endpoint == YuiAiEndpoint.Local) && SupportsSharedSearch)
                    reply = await SendSharedSearchTurnAsync(request, endpoint, trip, token);
                else
                    reply = await SendChatViaRuntimeAsync(request, endpoint, token);
            }
            catch (InvalidOperationException e) when (trip != null && e.Data.Contains("Yui.UnverifiedSearch"))
            {
                token.ThrowIfCancellationRequested();
                return OfflineRoute(trip);
            }

            if (product != null && endpoint == YuiAiEndpoint.DirectOpenAi && scope == toolScope &&
                !secretMode && !token.IsCancellationRequested)
            {
                reply.SpokenText = YuiDailySpeech.ProductSummary(ResolveSpeechText(reply));
                SaveProduct(product, reply);
            }
            if (lookup.Kind == YuiDailyLookup.Kind.Product || lookup.Kind == YuiDailyLookup.Kind.Dining) reply.ShowBeginning = true;
            if (researchEligible) RememberResearch(request, query, reply, scope, token);
            if (trip != null) reply.Text = AddRouteLink(reply.Text, trip);
            return reply;
        }

        // Keep original citation numbering, including when a route is added to
        // returned search results. A standalone Markdown URL is expanded in chat.
        private static string AddRouteLink(string answer, YuiTransitPlan trip)
        {
            answer = (answer ?? "").TrimEnd();
            if (answer.Contains(trip.Url)) return answer;
            var body = LocalSearchDialogueText(answer);
            var footer = body == answer ? SearchSourceHeading : answer.Substring(body.Length).TrimEnd() + "\n";
            return body + (body.Length > 0 ? "\n\n" : "") + trip.Summary + footer + "[" + trip.LinkLabel + "](" + trip.Url + ")";
        }

        private static ChatResponse OfflineRoute(YuiTransitPlan trip)
        {
            const string note = "時刻表は未確認です。リンク先で利用日時を指定して、乗換を確認してください。";
            return DailyReply(AddRouteLink(note, trip), note);
        }
    }
}
