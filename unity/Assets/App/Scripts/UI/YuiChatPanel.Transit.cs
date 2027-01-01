using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.UI
{
    public sealed partial class YuiChatPanel
    {
        private async Task<ChatResponse> SendTransitAsync(YuiTransitPlan trip, CancellationToken token)
        {
            var scope = toolScope;
            var mode = conversationMode;
            var interaction = chatInteractionMode;
            void CheckScope()
            {
                token.ThrowIfCancellationRequested();
                if (scope != toolScope || secretMode || mode != conversationMode || interaction != chatInteractionMode)
                    throw new OperationCanceledException();
            }

            CheckScope();
            var day = trip.WhenJst.ToString("M月d日", CultureInfo.InvariantCulture);
            var time = trip.WhenJst.ToString("HH':'mm", CultureInfo.InvariantCulture);
            var role = trip.DepartureOrArrivalUnspecified ? "" : trip.ArriveBy ? "までに到着" : "出発";
            bool arrival = trip.ArriveBy;
            var client = trainClient;
            (YuiTransitClient.Status status, YuiTransitResult route) result;
            if (!trip.DepartureOrArrivalUnspecified && client.TryGetCached(trip, arrival, out var cached))
                result = (YuiTransitClient.Status.Ok, cached);
            else
            {
                bool selected = await ConfirmDailyServiceAsync(TrainConsent, "乗換案内 · Transit（無料）",
                    $"{trip.Origin} → {trip.Destination}\n{day} {time} {role}\n\n駅名・駅IDと日時を送ります。会話や現在地は送りません。",
                    "この条件で検索", trip.RequiresReview, trip.DepartureOrArrivalUnspecified, scope, token);
                CheckScope();
                if (trip.DepartureOrArrivalUnspecified) arrival = selected;
                result = await client.SearchAsync(trip, arrival, token);
                CheckScope();
            }
            dailyContext.RememberTransit(DateTimeOffset.UtcNow, trip, arrival, result.status);
            if (result.status == YuiTransitClient.Status.Ok)
                return DailyReply(day + "　" + result.route.Text, result.route.Speech, true);

            string error;
            switch (result.status)
            {
                case YuiTransitClient.Status.OriginUnknown:
                case YuiTransitClient.Status.DestinationUnknown:
                    var station = result.status == YuiTransitClient.Status.OriginUnknown ? trip.Origin : trip.Destination;
                    error = $"「{station}」の駅を特定できませんでした。正式な駅名で出発駅と到着駅をもう一度教えてください。";
                    break;
                case YuiTransitClient.Status.NoRoute:
                    error = "この条件で案内できる電車の経路を確認できませんでした。日時や駅を変えてみてください。";
                    break;
                default:
                    error = "乗換情報を取得できませんでした。通信状況を確認して、少し後にもう一度お試しください。";
                    break;
            }
            return DailyReply(error, error);
        }
    }
}
