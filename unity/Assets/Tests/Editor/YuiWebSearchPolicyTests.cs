using NUnit.Framework;
using Newtonsoft.Json.Linq;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public class YuiWebSearchPolicyTests
    {
        [TestCase("今日の東京の天気を調べて",true)]
        [TestCase("Search the web for Unity release notes",true)]
        [TestCase("乗換案内をお願いします",true)]
        [TestCase("次のバスの時刻表は？",true)]
        [TestCase("この時刻表から検索せずに答えて",false)]
        [TestCase("今日は検索しないで",false)]
        [TestCase("こんにちは",false)]
        public void SearchToolsAreOfferedForCurrentInformation(string message,bool enabled)
        {
            var payload=YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest{Message=message},"gpt-test");
            Assert.AreEqual(enabled,payload["tools"]!=null);
            Assert.AreEqual(false,payload["store"].Value<bool>());
        }
        [TestCase("東京駅を出て、新宿駅へ向かいます。乗り換えの案内をお願いします。",true)]
        [TestCase("池袋駅から横浜駅までの乗換案内",true)]
        [TestCase("東京駅の終電を調べて",true)]
        [TestCase("Look up the last train from Shibuya",true)]
        [TestCase("格安SIMへの乗り換えを調べて",false)]
        [TestCase("駅で乗り換えに失敗したよ",false)]
        [TestCase("東京駅の時刻表を検索しないで教えて",false)]
        [TestCase("今日はいい天気",false)]
        public void ForceWebOnlyForExplicitTransitRequests(string message, bool required)
        {
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message=message }, "gpt-test");
            Assert.AreEqual(required ? "required" : null, (string)payload["tool_choice"]);
            if (!required) return;
            Assert.AreEqual(1, payload["tools"].Value<JArray>().Count);
            Assert.AreEqual("web_search", (string)payload["tools"][0]["type"]);
        }

        [TestCase("テレビが欲しいな。65インチで有機ELで日本製がいいな。評判がいいやつをリストアップしてくれ")]
        [TestCase("仕事用に新しい機種を買う。予算は10万円以内で候補を比較して。")]
        [TestCase("札幌は明日雨？")]
        [TestCase("日曜の横浜駅周辺のカフェでおすすめあるかな")]
        [TestCase("東京国立博物館の営業時間は？")]
        [TestCase("A社B型の価格と在庫を知りたい")]
        [TestCase("中央線は今遅れてる？")]
        [TestCase("Find a restaurant in Kyoto for dinner")]
        [TestCase("Compare models under my budget with independent reviews")]
        [TestCase("今の日本の首相は誰？")]
        [TestCase("今日のドル円の為替を教えて")]
        [TestCase("What is the latest version of Unity?")]
        [TestCase("東京の週末のイベントを挙げて")]
        [TestCase("昨日の野球の試合結果")]
        [TestCase("今日のニュースを要約して")]
        [TestCase("東京駅から新宿駅への行き方")]
        public void ClearRequestsForCurrentPublicInformationRequireLookup(string message)
        {
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message = message }, "test");
            Assert.AreEqual("required", (string)payload["tool_choice"]);
            Assert.AreEqual("web_search", (string)payload["tools"][0]["type"]);
            Assert.IsFalse((bool)payload["store"]);
            StringAssert.DoesNotContain("Open each requested URL", (string)payload["instructions"]);
            StringAssert.Contains("label alternatives", (string)payload["instructions"]);
        }

        [TestCase("https://example.org/timetableを要約して")]
        [TestCase("この記事を要約して。https://example.org/timetable")]
        [TestCase("Summarize this page https://EXAMPLE.org/timetable#intro.")]
        [TestCase("/search https://example.org/timetable")]
        public void PageRequestsRequireOpeningTheExactLinkAndKeepUrlsSilent(string message)
        {
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message = message }, "test");
            Assert.AreEqual("required", (string)payload["tool_choice"]);
            StringAssert.Contains("Open each requested URL", (string)payload["instructions"]);
            var root = JObject.Parse(@"{
                'output':[
                  {'type':'web_search_call','status':'completed','action':{'type':'open_page','url':'https://example.org/timetable'}},
                  {'type':'message','content':[{'type':'output_text','text':'{""text"":""1番線です。""}'}]}
                ]}");
            var reply = YuiDirectOpenAiClient.ParseChatResponse(root.ToString(), searchRequired: true, requestMessage: message);
            StringAssert.Contains("https://example.org/timetable", reply.Text);
            Assert.AreEqual("1番線です。", reply.SpokenText);

            root["output"][0]["action"]["url"] = "https://example.org/Timetable";
            root["output"][1]["content"][0]["annotations"] =
                JArray.Parse("[{'type':'url_citation','url':'https://example.org/timetable'}]");
            var ex = Assert.Throws<System.InvalidOperationException>(() =>
                YuiDirectOpenAiClient.ParseChatResponse(root.ToString(), searchRequired: true, requestMessage: message));
            StringAssert.Contains("本文取得を確認できません", ex.Message);
        }

        [TestCase("https://user:PRIVATE@example.org/")]
        [TestCase("http://127.0.0.1/")]
        [TestCase("http://[::1]/")]
        [TestCase("http://localhost/")]
        [TestCase("https://printer.local/")]
        [TestCase("file:///tmp/yui-fixture/doc")]
        [TestCase("http://intranet/")]
        [TestCase("https://example.org/x?token=PRIVATE")]
        [TestCase("https://example.org/#access_token=PRIVATE")]
        [TestCase("https://example.org/reset/PRIVATE")]
        [TestCase("https://example.org/ok https://example.org/?X-Amz-Signature=PRIVATE")]
        [TestCase("https://example.org/okとhttps://localhost/xを比較して")]
        [TestCase("//10.0.1.1/service")]
        public void PrivateLinksAreRejectedBeforeLookup(string url)
        {
            foreach (var message in new[] { "この記事を要約して " + url, "/search " + url })
            {
                Assert.IsFalse(YuiWebSearchPolicy.ShouldOffer(message));
                var ex = Assert.Throws<System.InvalidOperationException>(() =>
                    YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message = message }, "test"));
                StringAssert.DoesNotContain("PRIVATE", ex.Message);
            }
        }

        [Test]
        public void EveryLinkInAComparisonMustBeOpened()
        {
            const string first = "https://example.com/article-with-a-long-and-descriptive-public-title";
            const string second = "https://example.jp/item?id=5";
            var message = first + "と" + second + "を比較して";
            Assert.IsTrue(YuiWebSearchPolicy.ShouldOffer(message));
            JObject Open(string url) => new JObject {
                ["type"] = "web_search_call", ["status"] = "completed",
                ["action"] = new JObject { ["type"] = "open_page", ["url"] = url }
            };
            var calls = new JArray(Open(first));
            var root = new JObject { ["output"] = calls, ["output_text"] = @"{""text"":""結果です。""}" };
            Assert.Throws<System.InvalidOperationException>(() =>
                YuiDirectOpenAiClient.ParseChatResponse(root.ToString(), searchRequired: true, requestMessage: message));
            calls.Add(Open(second));
            var reply = YuiDirectOpenAiClient.ParseChatResponse(root.ToString(), searchRequired: true, requestMessage: message);
            StringAssert.Contains(second, reply.Text);
        }

        [TestCase("平安時代の装束はどういうもの？")]
        [TestCase("代わりになるのはどれだろう")]
        [TestCase("それなら大阪は？")]
        [TestCase("今夜の天気を教えて")]
        [TestCase("近くのお店を探して")]
        [TestCase("Find a good restaurant near me")]
        public void UnrecognizedRequestsAndMissingPlacesAllowAutomaticChoice(string message)
        {
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message = message }, "test");
            Assert.IsNotNull(payload["tools"]);
            Assert.IsNull(payload["tool_choice"]);
        }

        [TestCase("今日はいい天気だね")]
        [TestCase("あー疲れた、コーヒー飲みたいな。")]
        [TestCase("ありがとう！")]
        [TestCase("「新宿駅の終電を教えて」を英語にして")]
        [TestCase("明日の天気を題材に物語を書いて")]
        [TestCase("この価格表を要約して")]
        [TestCase("最新の在庫を検索しないで、添付だけで比較して")]
        [TestCase("Translate the latest news into Japanese")]
        [TestCase("Don't search for new prices. Compare these models.")]
        [TestCase("検索不要。https://example.org/ を開かずにこの文章を要約して")]
        public void LocalTasksAndSmallTalkDoNotOfferPaidTools(string message)
        {
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message = message }, "test");
            Assert.IsNull(payload["tools"]);
            Assert.IsNull(payload["tool_choice"]);
            Assert.AreEqual(700, (int)payload["max_output_tokens"]);
            StringAssert.DoesNotContain("web_search", (string)payload["instructions"]);
        }

        [Test]
        public void HistoryDoesNotForceAPaidToolOnTheNextTurn()
        {
            var request = new ChatRequest { Message = "ありがとう" };
            request.Context.Extra[YuiPhysicalAI.Avatar.YuiCharacterDialogueStore.ContextKey] =
                "[{\"User\":\"電子レンジの価格と在庫を教えて\"}]";
            var thanks = YuiDirectOpenAiClient.BuildResponsesPayload(request, "test");
            Assert.IsNull(thanks["tools"]);
            request.Message = "他には？";
            var next = YuiDirectOpenAiClient.BuildResponsesPayload(request, "test");
            Assert.IsNotNull(next["tools"]);
            Assert.IsNull(next["tool_choice"]);
            StringAssert.Contains("電子レンジ", (string)next["input"][0]["content"]);
            StringAssert.DoesNotContain("電子レンジ", (string)next["instructions"]);
        }

        [Test]
        public void SourceAnnotationsRemainClickableButAreNotSpoken()
        {
            var annotation=new JObject{["type"]="url_citation",["title"]="Official source",["url"]="https://example.com/news"};
            var response=new JObject{["output"]=new JArray(new JObject{["type"]="message",["content"]=new JArray(new JObject{
                ["type"]="output_text",["text"]=new JObject{["text"]="調べた結果です。"}.ToString(),
                ["annotations"]=new JArray(annotation,annotation.DeepClone(),new JObject{["type"]="url_citation",["url"]="file:///private/data"})})})};
            var parsed=YuiDirectOpenAiClient.ParseChatResponse(response.ToString());
            StringAssert.Contains("https://example.com/news",parsed.Text);
            Assert.AreEqual(1,parsed.Text.Split(new[]{"https://example.com/news"},System.StringSplitOptions.None).Length-1);
            StringAssert.DoesNotContain("file:",parsed.Text);
            Assert.AreEqual("調べた結果です。",parsed.SpokenText);
        }

        [Test]
        public void RepeatedInlineSourcesAndTrailingReferenceListShareOneNumberPerDestination()
        {
            var raw = JObject.Parse(@"{
                'output':[
                  {'type':'web_search_call','status':'completed','action':{'sources':[{'type':'url','url':'https://consulted.test/only'}]}},
                  {'type':'message','content':[{'type':'output_text','annotations':[
                    {'type':'url_citation','title':'運賃表','url':'https://example.org/fares?from=1&to=2'},
                    {'type':'url_citation','title':'公式時刻表','url':'https://example.org/time'},
                    {'type':'url_citation','title':'補足','url':'https://example.org/Time'}
                  ]}]}
                ]}");
            const string text = "出発 ([example.org](https://example.org/time))\n" +
                "運賃 ([example.org](https://example.org/fares?from=1&to=2&utm_source=openai))\n" +
                "到着 [時刻](https://example.org/time)\n\n出典：\n・時刻表 https://example.org/time\n" +
                "・運賃 https://example.org/fares?from=1&to=2\n・その他 https://example.org/extra";
            var joined = YuiWebSearchPolicy.AppendCitations(text, raw);
            Assert.AreEqual("出発 [1]\n運賃 [2]\n到着 時刻[1]\n\nSources\n" +
                "[1] [公式時刻表](https://example.org/time)\n[2] [運賃表](https://example.org/fares?from=1&to=2)\n" +
                "[3] [その他](https://example.org/extra)\n[4] [補足](https://example.org/Time)", joined);
            var links = YuiPhysicalAI.UI.YuiChatLinkUtility.Parse(joined).Links;
            Assert.AreEqual(4, links.Count);
            Assert.AreEqual("公式時刻表", links[0].Label);
            Assert.AreEqual("https://example.org/fares?from=1&to=2", links[1].Url);
        }

        [Test]
        public void ARepeatedOfficialLinkDoesNotDuplicateItsMarker()
        {
            var search = JObject.Parse("{'output':[{'type':'web_search_call','status':'completed'}]}");
            var result = YuiWebSearchPolicy.AppendCitations("候補 https://example.org/guide 公式： https://example.org/guide", search);
            Assert.AreEqual("候補 [1]\n\nSources\n[1] [example.org](https://example.org/guide)", result);
        }

        [Test]
        public void AnswerLinksArePreservedWithoutAnnotationsOrFallbackPagesAndCodeIsNotCited()
        {
            var search = JObject.Parse("{'output':[{'type':'web_search_call','status':'completed'}]}");
            const string example = "例は \u0060https://example.org/demo\u0060。";
            var result = YuiWebSearchPolicy.AppendCitations(example + "\n案内 https://example.org/guide。", search);
            Assert.AreEqual(example + "\n案内 [1]。\n\nSources\n[1] [example.org](https://example.org/guide)", result);
        }
    }
}
