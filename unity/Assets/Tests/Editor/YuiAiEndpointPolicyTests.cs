using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using YuiPhysicalAI.Api;
using YuiPhysicalAI.Core;
using YuiPhysicalAI.LocalAI;
using YuiPhysicalAI.UI;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiAiEndpointPolicyTests
    {
        private static HealthResponse Backend(bool key) => new HealthResponse { Status = "ok",
            Providers = new Dictionary<string, object> { ["chat_provider"] = "openai", ["openai_configured"] = key } };

        private const BindingFlags PanelMember = BindingFlags.Instance | BindingFlags.NonPublic;
        private const string Product = "日本製で65インチの有機ELテレビ、評判の良い候補を比較して。";

        private static void Set(YuiChatPanel panel, string name, object value) =>
            typeof(YuiChatPanel).GetField(name, PanelMember).SetValue(panel, value);

        private static object Call(YuiChatPanel panel, string name, params object[] args) =>
            typeof(YuiChatPanel).GetMethod(name, PanelMember).Invoke(panel, args);

        private static void WithPanel(System.Action<YuiChatPanel> check)
        {
            var owner = new GameObject("IsolatedRoutingTest");
            owner.SetActive(false);
            const string source = "Yui.LocalSearch.Provider", suggest = "Yui.LocalSearch.Suggest";
            var oldSource = PlayerPrefs.GetInt(source, -1);
            var oldSuggest = PlayerPrefs.GetInt(suggest, -1);
            try
            {
                PlayerPrefs.SetInt(source, 0);
                PlayerPrefs.SetInt(suggest, 0);
                var panel = owner.AddComponent<YuiChatPanel>();
                Set(panel, "conversationMode", YuiConversationModes.Stable);
                check(panel);
            }
            finally
            {
                if (oldSource < 0) PlayerPrefs.DeleteKey(source); else PlayerPrefs.SetInt(source, oldSource);
                if (oldSuggest < 0) PlayerPrefs.DeleteKey(suggest); else PlayerPrefs.SetInt(suggest, oldSuggest);
                Object.DestroyImmediate(owner);
            }
        }

        [TestCase("今日の日付と、今の時刻を教えて", true)]
        [TestCase("ここの天気を教えて", true)]
        [TestCase("明日17時45分発、茅場町駅から八潮駅まで", true)]
        [TestCase("こんにちは", false)]
        [TestCase("/search 東京の天気", false)]
        [TestCase("テレビのおすすめを比較して", false)]
        public void OnlyDedicatedAnswersMaySkipChatPreparation(string input, bool dedicated)
        {
            WithPanel(panel => {
                Set(panel, "backendUrl", "http://127.0.0.1:8005");
                Assert.That(Call(panel, "PlanDedicatedLookup", input) != null, Is.EqualTo(dedicated));
                Set(panel, "secretMode", true);
                Assert.IsNull(Call(panel, "PlanDedicatedLookup", input));
            });
        }

        [TestCase(false, YuiAiEndpoint.Local)]
        [TestCase(true, YuiAiEndpoint.DirectOpenAi)]
        public void StandaloneAutoSkipsEmptyBackend(bool key, YuiAiEndpoint expected)
        {
            WithPanel(panel => {
                Set(panel, "backendUrl", "");
                Set(panel, "client", new YuiBackendClient("", allowUnconfigured: true));
                Set(panel, "routingBackendHealth", Backend(true));
                Set(panel, "openAiApiKey", key ? "synthetic" : "");
                var resolved = (Task<YuiAiEndpoint>)Call(panel, "SelectAiEndpointAsync", YuiLocalAiCapability.Chat, CancellationToken.None);
                Assert.AreEqual(expected, resolved.GetAwaiter().GetResult());
            });
        }

        [Test]
        public void AutoDirectDoesNotReuseLocalComparison()
        {
            WithPanel(panel => {
                PlayerPrefs.SetInt("Yui.LocalSearch.Provider", 3);
                PlayerPrefs.SetInt("Yui.LocalSearch.Suggest", 1);
                Set(panel, "backendUrl", "");
                Set(panel, "openAiApiKey", "synthetic");
                var local = Call(panel, "ProductKey", Product, YuiAiEndpoint.Local);
                var direct = Call(panel, "ProductKey", Product, YuiAiEndpoint.DirectOpenAi);
                Assert.NotNull(local);
                Assert.NotNull(direct);
                Assert.AreNotEqual(local, direct);
            });
        }

        [TestCase(YuiAiEndpoint.DirectOpenAi)]
        [TestCase(YuiAiEndpoint.Backend)]
        [TestCase(YuiAiEndpoint.Local)]
        public void OrdinaryAutoTurnKeepsTheEndpointAlreadyChosenForThisRequest(YuiAiEndpoint endpoint)
        {
            WithPanel(panel => {
                var router = new YuiAiRuntimeRouter(new YuiLocalAiService(new YuiMockLocalAiRuntime(YuiLocalAiCapability.Chat)),
                    (_, __) => Task.FromResult(new ChatResponse { Text = "backend" }),
                    (_, __, ___, ____) => throw new AssertionException("Unexpected STT"),
                    (_, __, ___, ____, _____) => throw new AssertionException("Unexpected vision")) {
                    SelectEndpoint = (_, __) => throw new AssertionException("Chat endpoint was selected twice"),
                    DirectChat = (_, __) => Task.FromResult(new ChatResponse { Text = "direct" })
                };
                Set(panel, "aiRuntimeRouter", router);
                var result = (Task<ChatResponse>)Call(panel, "SendDailyOrChatAsync",
                    new ChatRequest { Message = "こんにちは" }, endpoint, CancellationToken.None);
                var answer = result.GetAwaiter().GetResult().Text;
                if (endpoint == YuiAiEndpoint.Local) Assert.That(answer, Is.Not.Empty.And.Not.EqualTo("backend").And.Not.EqualTo("direct"));
                else Assert.AreEqual(endpoint == YuiAiEndpoint.Backend ? "backend" : "direct", answer);
            });
        }

        [TestCase(false, false, YuiAiEndpoint.Local)]
        [TestCase(false, true, YuiAiEndpoint.DirectOpenAi)]
        [TestCase(true, false, YuiAiEndpoint.Backend)]
        [TestCase(true, true, YuiAiEndpoint.Backend)]
        public void AutomaticUsesConfiguredEndpointForBothVoiceAndText(bool backendKey, bool appKey, YuiAiEndpoint expected)
        {
            foreach (var capability in new[] { YuiLocalAiCapability.Chat, YuiLocalAiCapability.Transcription })
                Assert.AreEqual(expected, YuiAiEndpointPolicy.Resolve(YuiConversationModes.Stable, Backend(backendKey), appKey, capability));
        }

        [Test]
        public void ExplicitModesNeverBorrowCredentialsOrChangeWithPlaybackVoice()
        {
            foreach (var tts in new[] { "server", "aivis", "server-http", "silent", "local-ai", "voicevox-native", "aivis-native" })
            foreach (var appKey in new[] { false, true })
            foreach (var backendKey in new[] { false, true })
            foreach (var entry in new[] { (YuiConversationModes.LocalAi, YuiAiEndpoint.Local),
                (YuiConversationModes.DirectOpenAi, YuiAiEndpoint.DirectOpenAi),
                (YuiConversationModes.BackendAi, YuiAiEndpoint.Backend),
                (YuiConversationModes.RealtimeVoice, YuiAiEndpoint.Backend),
                (YuiConversationModes.RealtimeVoicevox, YuiAiEndpoint.Backend),
                (YuiConversationModes.RealtimeAivis, YuiAiEndpoint.Backend),
                (YuiConversationModes.RealtimeTranslate, YuiAiEndpoint.Backend) })
            {
                Assert.AreEqual(entry.Item2, YuiAiEndpointPolicy.Resolve(entry.Item1, Backend(backendKey), appKey, YuiLocalAiCapability.Chat));
                var policy = YuiLocalAiRuntimePreferencePolicy.For(entry.Item1, tts, true, true);
                Assert.AreEqual(entry.Item1 == YuiConversationModes.LocalAi, policy.PreferLocalTranscription, entry.Item1 + "/" + tts);
            }
        }

        [Test]
        public void DirectVoiceAndChatNeverCallBackendEvenWhenBackendExists()
        {
            var calls = new List<string>();
            var router = new YuiAiRuntimeRouter(null,
                (_, __) => throw new AssertionException("Backend chat must not be called"),
                (_, __, ___, ____) => throw new AssertionException("Backend STT must not be called"),
                (_, __, ___, ____, _____) => throw new AssertionException("Backend vision must not be called"))
            {
                SelectEndpoint = (capability, token) => Task.FromResult(YuiAiEndpoint.DirectOpenAi),
                DirectTranscribe = (bytes, file, token) => { calls.Add("direct-stt"); return Task.FromResult(new SttResponse { Text = "test" }); },
                DirectChat = (request, token) => { calls.Add("direct-chat"); return Task.FromResult(new ChatResponse { Text = "reply" }); },
                DirectVision = (bytes, mime, token) => { calls.Add("direct-vision"); return Task.FromResult(new VisionResponse { Summary = "image" }); }
            };
            var transcript = router.TranscribeAsync(new byte[] { 1 }, "test.wav", 10, CancellationToken.None).GetAwaiter().GetResult();
            router.SendChatAsync(new ChatRequest { Message = transcript.Text }, CancellationToken.None).GetAwaiter().GetResult();
            router.AnalyzeImageAsync(new byte[] { 1 }, "test.png", "general", "image/png", CancellationToken.None).GetAwaiter().GetResult();
            CollectionAssert.AreEqual(new[] { "direct-stt", "direct-chat", "direct-vision" }, calls);
        }

        [Test]
        public void ReachableBackendWithoutKeyDoesNotAdvertiseRealtimeOrBackendChatReady()
        {
            var snapshot = YuiCapabilityMatrix.FromHealth(Backend(false), true, true, true, true);
            Assert.AreEqual(YuiCapabilityRoute.DirectApi, snapshot.Conversation(YuiConversationModes.Stable).Route);
            Assert.AreEqual(YuiCapabilityState.SetupRequired, snapshot.Conversation(YuiConversationModes.BackendAi).State);
            foreach (var mode in new[] { YuiConversationModes.RealtimeVoice, YuiConversationModes.RealtimeVoicevox,
                YuiConversationModes.RealtimeAivis, YuiConversationModes.RealtimeTranslate })
                Assert.AreEqual(YuiCapabilityState.SetupRequired, snapshot.Conversation(mode).State);
            Assert.IsTrue(snapshot.Conversation(YuiConversationModes.DirectOpenAi).Ready);
        }
    }
}
