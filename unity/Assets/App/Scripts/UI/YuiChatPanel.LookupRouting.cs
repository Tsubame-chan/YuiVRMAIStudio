using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using YuiPhysicalAI.Api;
using YuiPhysicalAI.Core;
using YuiPhysicalAI.LocalAI;
using static YuiPhysicalAI.UI.YuiSimpleDialog;

namespace YuiPhysicalAI.UI
{
    public sealed partial class YuiChatPanel
    {
        // These grants are limited to structured fields, never free text or a paid AI.
        private const string TrainConsent = "https://api.transit.ls8h.com/api/v1/plan";
        private const string ForecastConsent = "https://www.jma.go.jp/bosai/forecast";
        private YuiTransitClient trainClient = new();
        private YuiLookupCache<string, string> forecasts = new(8, 5);
        private YuiLookupCache<string, ChatResponse> products = new(1, 2);

        private void ClearLookupSession()
        {
            trainClient = new YuiTransitClient();
            forecasts = new(8, 5);
            products = new(1, 2);
            ClearDailyContext();
        }

        private string ProductScope(LocalSearchSource source, bool backend)
        {
            var destination = source == LocalSearchSource.Searx ? PlayerPrefs.GetString(SearxUrlPref, "") : source.ToString();
            return (backend ? "PC " + backendUrl : "local") + "\n" + destination;
        }

        private string ProductKey(string message, YuiAiEndpoint endpoint)
        {
            if (!YuiDailyQuery.SimpleProduct(message)) return null;
            if (endpoint == YuiAiEndpoint.DirectOpenAi && IsDirectOpenAiConversationMode())
                return "openai\n" + message;
            if (!SupportsSharedSearch || ReadSearchSource() == LocalSearchSource.Off ||
                PlayerPrefs.GetInt(SearchSuggestPref, 0) != 1 || !SuggestLocalSearch(message)) return null;
            // Auto can resolve to OpenAI even with a separate local search
            // provider configured. Its answers must not share the local cache.
            return endpoint == YuiAiEndpoint.DirectOpenAi ? "openai\n" + message :
                ProductScope(ReadSearchSource(), endpoint == YuiAiEndpoint.Backend) + "\n" + message;
        }

        private async Task<bool> ConfirmDailyServiceAsync(string destination, string title, string detail,
            string action, bool mustReview, bool chooseTime, int scope, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            bool granted = YuiExternalDataConsent.HasPermission(destination);
            if (granted && !mustReview && !chooseTime) return false;
            // The first affirmative action grants the named service only. Later
            // prompts are for ambiguous travel details, never repeat authorization.
            int cut = detail.IndexOf("\n\n", StringComparison.Ordinal);
            if (granted && cut >= 0) detail = detail.Substring(0, cut);
            if (!granted) detail += "\n次回から同じ送信先の確認は省きます。";
            var dialog = OpenWorkDialog(title, detail);
            dialog.Body.supportRichText = false;
            var choice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (chooseTime)
            {
                dialog.AddButton("この時刻に出発", () => choice.TrySetResult(false));
                dialog.AddButton("この時刻までに到着", () => choice.TrySetResult(true));
            }
            else dialog.AddButton(granted ? action : "許可して検索", () => choice.TrySetResult(false));
            dialog.AddButton("キャンセル", () => choice.TrySetCanceled());
            dialog.FitToContent(610);
            bool arrival = await WaitForSearchChoiceAsync(dialog, choice, token);
            token.ThrowIfCancellationRequested();
            if (toolScope != scope || secretMode) throw new OperationCanceledException();
            if (!granted) YuiExternalDataConsent.Grant(destination);
            return arrival;
        }

        private void OpenDailySources()
        {
            var sheet = OpenWorkDialog(L("検索先と確認", "Search providers"),
                L("無料　Transit・気象庁・utctime.app\n現在地の天気だけAppleの位置情報を使用\n商品検索　選択したAIまたは検索サービスを使用\n\n乗換は非公式の予定時刻です。気象庁の予報と公共交通オープンデータセンター等の時刻表をYuiが編集しています。",
                  "Rail schedules use Transit, forecasts use JMA, and the clock uses utctime.app. Research uses your configured AI and search plan. Schedules are unofficial. Check operators for disruptions. Forecasts and ODPT data edited by Yui."));
            sheet.AddButton(L("検索の確認を元に戻す", "Reset search confirmations"), () => {
                YuiExternalDataConsent.Revoke(TrainConsent);
                YuiExternalDataConsent.Revoke(ForecastConsent);
                PlayerPrefs.DeleteKey(QueryGrant);
                PlayerPrefs.Save();
                ClearLookupSession();
                sheet.Close();
                SetStatus(L("次の検索で確認します", "Confirmation restored"));
            });
            sheet.AddButton("Transit", () => Application.OpenURL("https://transit.ls8h.com/terms#api"));
            sheet.AddButton("ODPT · CC BY 4.0", () => Application.OpenURL("https://creativecommons.org/licenses/by/4.0/"));
            sheet.AddButton(L("時刻表の提供元", "Timetable feeds"), () => Application.OpenURL("https://api.transit.ls8h.com/api/v1/feeds"));
            sheet.AddButton(L("気象庁", "JMA"), () => Application.OpenURL("https://www.jma.go.jp/bosai/forecast/"));
            sheet.FitToContent(660);
        }
    }
}
