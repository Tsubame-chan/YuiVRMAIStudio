using System;
using System.Threading;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.UI
{
    public sealed partial class YuiChatPanel
    {
        private YuiResearchThread research;

        private bool IsResearchFollowUp(string text) => research?.Matches(text, DateTimeOffset.UtcNow) == true;

        private bool PrepareResearch(ChatRequest request, bool eligible, YuiDailyQuery lookup, ref string query)
        {
            var previous = research;
            research = null; // Consume on any turn, including failures, non-direct turns and subject changes.
            if (!eligible || previous == null || lookup.Clock || lookup.DeviceWeatherDay != null ||
                lookup.AskWeatherDay != null || lookup.Forecast != null || lookup.Trip != null ||
                !previous.Apply(request, DateTimeOffset.UtcNow, out var revised)) return false;
            lookup.Kind = previous.Topic;
            // Sorting the existing list does not need another clock check.
            if (!YuiResearchThread.ReorderOnly(request.Message)) query = revised;
            return true;
        }

        private void RememberResearch(ChatRequest request, string query, ChatResponse reply, int scope, CancellationToken token)
        {
            if (scope != toolScope || secretMode || token.IsCancellationRequested) return;
            if (request.ResearchSource != null && YuiResearchThread.ReorderOnly(request.Message))
            {
                // Keep the evidence and original expiry, even if the model returned
                // only a single cheapest item. Sorting is not a fresh lookup.
                research = request.ResearchSource;
                return;
            }
            if (reply?.Text == null || !reply.Text.Contains(SearchSourceHeading) ||
                YuiChatLinkUtility.Parse(reply.Text).Links.Count == 0) return;
            research = YuiResearchThread.Begin(request, query, DateTimeOffset.UtcNow, LocalSearchDialogueText(reply.Text));
        }
    }
}
