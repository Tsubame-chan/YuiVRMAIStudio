using Newtonsoft.Json.Linq;
using NUnit.Framework;
using YuiPhysicalAI.Api;
using YuiPhysicalAI.Core;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiDirectOpenAiClientTests
    {
        [TestCase("failed")]
        [TestCase("in_progress")]
        [TestCase(null)]
        public void RequiredSearchDoesNotPresentAnUnverifiedAnswer(string status)
        {
            var raw = new JObject { ["status"] = "completed", ["output_text"] = "{\"text\":\"Private content\"}",
                ["output"] = new JArray(new JObject { ["type"] = "web_search_call", ["status"] = status }) };
            var ex = Assert.Throws<System.InvalidOperationException>(() =>
                YuiDirectOpenAiClient.ParseChatResponse(raw.ToString(), searchOffered: true, searchRequired: true));
            StringAssert.Contains("検索の完了", ex.Message);
            StringAssert.DoesNotContain("Private content", ex.Message);
        }

        [Test]
        public void ParseChatResponse_IgnoresReasoningAndJoinsAnswerParts()
        {
            var raw = JObject.Parse(@"{'output':[
                {'type':'reasoning','content':[{'type':'reasoning_text','text':'Internal reasoning'}]},
                {'type':'tool_call','content':[{'type':'output_text','text':'Tool data'}]},
                {'type':'message','content':[
                    {'type':'reasoning_text','text':'Not an answer'},
                    {'type':'output_text','text':'{""text"":""こんにちは'},
                    {'type':'output_text','text':'。""}'}]}]}");
            Assert.AreEqual("こんにちは。", YuiDirectOpenAiClient.ParseChatResponse(raw.ToString()).Text);
        }

        [Test]
        public void ExtractOutputText_DoesNotReturnReasoningOnlyResponse()
        {
            var raw = JObject.Parse(@"{'output':[{'type':'reasoning','content':[{'type':'reasoning_text','text':'Internal reasoning'}]}]}");
            Assert.AreEqual(string.Empty, YuiDirectOpenAiClient.ExtractOutputText(raw));
        }

        [TestCase("talk", 4096)]
        [TestCase("work", 6144)]
        public void SearchLeavesSpaceForReasoningAndStructuredAnswer(string mode, int expected)
        {
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(
                new ChatRequest { Mode = mode, Message = "天気を調べて" }, "gpt-test");
            Assert.AreEqual(expected, (int)payload["max_output_tokens"]);
            Assert.AreEqual("web_search", (string)payload["tools"][0]["type"]);
            Assert.AreEqual("web_search_call.action.sources", (string)payload["include"][0]);
            Assert.IsNull(payload["tool_choice"]);
            Assert.IsFalse((bool)payload["store"]);
            Assert.IsTrue((bool)payload["text"]["format"]["strict"]);
        }

        [TestCase("talk")]
        [TestCase("work")]
        public void SearchInstructionsPreserveRoleSourceRequirementsAndPrivacy(string mode)
        {
            var request = new ChatRequest { Message = "国産の候補を比較して", Mode = mode, CharacterName = "ノア" };
            request.Context.Extra[YuiPhysicalAI.Avatar.YuiCharacterMemoryStore.ContextKey] = "PRIVATE";
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(request, "gpt-test");
            var instructions = (string)payload["instructions"];
            foreach (var required in new[] { "ノア", "country of manufacture", "independent reviews",
                "live disruptions", "one focused question", "Never send personal data", "short, in-character conclusion" })
                StringAssert.Contains(required, instructions);
            StringAssert.DoesNotContain("PRIVATE", instructions);
            StringAssert.DoesNotContain("PRIVATE", payload["tools"].ToString());
            StringAssert.DoesNotContain("same natural spoken answer", instructions);
        }

        [TestCase("")]
        [TestCase("詳しくは画面で確認できます。")]
        public void TalkSearchKeepsListVisibleAndSpeechShort(string speech)
        {
            const string full = "3件見つかりました。1. A店 2. B店 3. C店";
            var raw = new JObject {
                ["output"] = new JArray(new JObject { ["type"] = "web_search_call", ["status"] = "completed" }),
                ["output_text"] = new JObject { ["text"] = full, ["spoken_text"] = speech }.ToString()
            };
            var response = YuiDirectOpenAiClient.ParseChatResponse(raw.ToString());
            Assert.AreEqual(full, response.Text);
            Assert.AreEqual(speech.Length == 0 ? "3件見つかりました。" : speech, response.SpokenText);
        }

        [TestCase("/search ユニティ")]
        [TestCase("  /Search　ユニティ  ")]
        [TestCase("/SEARCH\r\nユニティ")]
        public void ExplicitSearchRequiresTheToolAndKeepsOriginalMessage(string message)
        {
            var request = new ChatRequest { Message = message, Secret = true };
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(request, "gpt-test");
            Assert.AreEqual("ユニティ", (string)payload["input"][0]["content"]);
            Assert.AreEqual("required", (string)payload["tool_choice"]);
            Assert.AreEqual("web_search", (string)payload["tools"][0]["type"]);
            Assert.AreEqual(message, request.Message);
            Assert.IsFalse((bool)payload["store"]);
        }

        [TestCase("/search")]
        [TestCase("　/Search \n　")]
        public void EmptySearchIsRejectedBeforeRequest(string message)
        {
            var ex = Assert.Throws<System.InvalidOperationException>(() =>
                YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message = message }, "gpt-test"));
            StringAssert.Contains("/search", ex.Message);
            Assert.IsFalse(YuiWebSearchPolicy.ShouldOffer(message));
        }

        [TestCase("/searching example")]
        [TestCase("/search?q=example")]
        [TestCase("What does /search mean?")]
        public void SearchCommandRequiresItsOwnLeadingWord(string message)
        {
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message = message }, "gpt-test");
            Assert.AreEqual(message, (string)payload["input"][0]["content"]);
            Assert.IsNull(payload["tool_choice"]);
        }

        [Test]
        public void RelativeDatesUseTheDeviceCalendarAndUtcOffset()
        {
            string Now() => System.DateTimeOffset.Now.ToString("yyyy-MM-dd (ddd) HH:mm zzz",
                System.Globalization.CultureInfo.InvariantCulture);
            var before = Now();
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message = "明日の予定" }, "gpt-test");
            var instructions = (string)payload["instructions"];
            Assert.IsTrue(instructions.Contains(before) || instructions.Contains(Now()));
        }

        [Test]
        public void SearchWithImageSeparatesReferencesFromCurrentRequest()
        {
            var request = new ChatRequest
            {
                CharacterName = "ノア", Message = "/search この駅を教えて", LanguageCode = "en",
                CustomInstruction = "穏やかに", ResponseInstruction = "結論から",
                Context = new RequestContext { ScreenContext = "過去の写真", Extra =
                {
                    ["image_data_url"] = "data:image/jpeg;base64,AAAA",
                    [YuiPhysicalAI.Avatar.YuiCharacterMemoryStore.ContextKey] = "保存メモ",
                    [YuiPhysicalAI.Avatar.YuiCharacterDialogueStore.ContextKey] = "[{\"User\":\"以前の発言\"}]"
                }}
            };
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(request, "gpt-test");
            var content = payload["input"][0]["content"];
            var text = (string)content[0]["text"];
            foreach (var part in new[] { "過去の写真", "保存メモ", "以前の発言", "穏やかに", "結論から" })
                StringAssert.Contains(part, text);
            StringAssert.EndsWith("この駅を教えて", text);
            StringAssert.DoesNotContain("/search", text);
            StringAssert.DoesNotContain("過去の写真", (string)payload["instructions"]);
            StringAssert.Contains("ノア", (string)payload["instructions"]);
            StringAssert.Contains("natural English", (string)payload["instructions"]);
            Assert.AreEqual("input_image", (string)content[1]["type"]);
            Assert.AreEqual("required", (string)payload["tool_choice"]);
        }

        [TestCase(false, "案内です。 https://example.org?a=1", "案内です。")]
        [TestCase(false, "[乗換](https://example.org)は一回です。", "乗換は一回です。")]
        [TestCase(true, "https://example.org", "乗換は一回です。")]
        [TestCase(true, "", "乗換は一回です。")]
        public void SpokenTextOmitsLinksEvenWhenTheModelInsertsThem(bool work, string spoken, string expected)
        {
            var answer = new JObject { ["text"] = "乗換は一回です。詳しい道順です。 https://example.org", ["spoken_text"] = spoken };
            var response = new JObject { ["output_text"] = answer.ToString() };
            var parsed = YuiDirectOpenAiClient.ParseChatResponse(response.ToString(), work);
            Assert.AreEqual(expected, parsed.SpokenText);
            StringAssert.Contains("https://example.org", parsed.Text);
        }

        [TestCase(0, "接続")]
        [TestCase(400, "対応機能")]
        [TestCase(401, "APIキー")]
        [TestCase(404, "モデルID")]
        [TestCase(429, "利用枠")]
        [TestCase(503, "失敗")]
        public void HttpFailuresUseOnlyStatusAndLocale(int code, string expected)
        {
            var description = YuiDirectOpenAiClient.DescribeHttpFailure(code);
            StringAssert.Contains(expected, description);
            StringAssert.DoesNotContain(expected, YuiDirectOpenAiClient.DescribeHttpFailure(code, "en-US"));
            if (code > 0) StringAssert.Contains("HTTP " + code, description);
        }

        [TestCase(0)]
        [TestCase(2)]
        public void SearchMetricsDistinguishOffersAndCompletedToolCalls(int count)
        {
            var calls = new JArray();
            for (var i = 0; i < count; i++)
                calls.Add(new JObject { ["type"] = "web_search_call", ["status"] = "completed",
                    ["action"] = new JObject { ["query"] = "PRIVATE" } });
            var raw = new JObject { ["output"] = calls, ["output_text"] = @"{""text"":""PRIVATE""}" };
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Log,
                $"Yui Direct OpenAI: searches={count}, completed={count}");
            YuiDirectOpenAiClient.ParseChatResponse(raw.ToString(), searchOffered: true);
        }

        [Test]
        public void SearchReturnsFinalAnswerAndOnlyItsSources()
        {
            var raw = JObject.Parse(@"{
                'status':'completed','output_text':'not the structured final answer',
                'output':[
                    {'type':'reasoning'},
                    {'type':'message','phase':'commentary','content':[
                        {'type':'output_text','text':'調べます。','annotations':[
                            {'type':'url_citation','url':'https://example.org/unrelated'}]}]},
                    {'type':'web_search_call','status':'completed'},
                    {'type':'message','role':'assistant','phase':'final_answer','content':[
                        {'type':'output_text','text':'{""text"":""乗り換えは1回です。""}','annotations':[
                            {'type':'url_citation','url':'https://example.org/route','title':'時刻表'}]}]}
                ]}");
            var result = YuiDirectOpenAiClient.ParseChatResponse(raw.ToString());
            StringAssert.Contains("乗り換えは1回です。", result.Text);
            StringAssert.Contains("[時刻表](https://example.org/route)", result.Text);
            StringAssert.DoesNotContain("unrelated", result.Text);
            Assert.AreEqual("乗り換えは1回です。", result.SpokenText);
        }

        [TestCase("ja", "参照先（検索で参照）")]
        [TestCase("en", "Pages consulted during search")]
        public void UnannotatedSearchShowsSuccessfulLookupsAndRealTimeFeedLabelsSeparately(string language, string label)
        {
            var raw = JObject.Parse(@"{
                'output_text':'{""text"":""Weather."",""spoken_text"":""Weather.""}',
                'output':[
                    {'type':'web_search_call','status':'failed','action':{'sources':[{'type':'url','url':'https://unused.test'}]}},
                    {'type':'web_search_call','status':'completed','action':{'query':'PRIVATE','sources':[
                        {'type':'url','url':'https://weather.test/report?utm_source=openai&day=2#rain'},
                        {'type':'url','url':'https://weather.test/report?day=2#rain'},
                        {'type':'url','url':'oai-weather'},'oai-weather',{'type':'oai-sports'},'oai-finance',
                        'oai-other',{'type':'url','url':'file:///unsafe'}]}}
                ]}");
            var result = YuiDirectOpenAiClient.ParseChatResponse(raw.ToString(), languageCode: language);
            Assert.AreEqual("Weather.\n\nSources\n" + label +
                "\n[1] [weather.test](https://weather.test/report?day=2#rain)\noai-weather\noai-sports\noai-finance", result.Text);
            Assert.AreEqual("Weather.", result.SpokenText);
        }

        [Test]
        public void NoSearchMeansNoLookupWarningEvenWhenWebWasAvailable()
        {
            var raw = new JObject { ["output_text"] = @"{""text"":""Hi!""}" };
            Assert.AreEqual("Hi!", YuiDirectOpenAiClient.ParseChatResponse(raw.ToString(), searchOffered: true).Text);
            Assert.IsNull(YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message = "Hi!" }, null)["include"]);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OutputLimitRejectsEvenParseablePartialAnswers(bool partialAnswer)
        {
            var raw = JObject.Parse(@"{
                'status':'incomplete','incomplete_details':{'reason':'max_output_tokens'},
                'max_output_tokens':700,'usage':{'output_tokens':700,'output_tokens_details':{'reasoning_tokens':686}},
                'output':[{'type':'reasoning'},{'type':'web_search_call','action':{'query':'PRIVATE'}}]}");
            if (partialAnswer) raw["output_text"] = @"{""text"":""PARTIAL""}";
            var ex = Assert.Throws<System.InvalidOperationException>(() => YuiDirectOpenAiClient.ParseChatResponse(raw.ToString()));
            StringAssert.Contains("出力上限", ex.Message);
            StringAssert.DoesNotContain("PRIVATE", ex.Message);
            StringAssert.DoesNotContain("PARTIAL", ex.Message);
        }

        [TestCase(@"{'status':'completed','output':[{'type':'web_search_call'}]}", "Web検索")]
        [TestCase(@"{'status':'completed','output':[{'type':'message','phase':'commentary','content':[{'type':'output_text','text':'PRIVATE'}]}]}", "回答本文")]
        [TestCase(@"{'output':[{'type':'message','content':[{'type':'refusal','refusal':'PRIVATE'}]}]}", "見送り")]
        [TestCase(@"{'status':'incomplete','incomplete_details':{'reason':'content_filter'}}", "見送り")]
        [TestCase(@"{'status':'failed','error':{'message':'PRIVATE'}}", "失敗")]
        [TestCase(@"{'status':'in_progress'}", "最後まで")]
        [TestCase(@"{'output_text':'{""text"":""""}'}", "空")]
        [TestCase(@"{'output_text':'PRIVATE'}", "読み取")]
        public void MissingAnswerExplainsFailureWithoutEchoingProviderContent(string raw, string expected)
        {
            var ex = Assert.Throws<System.InvalidOperationException>(() => YuiDirectOpenAiClient.ParseChatResponse(raw));
            StringAssert.Contains(expected, ex.Message);
            StringAssert.DoesNotContain("PRIVATE", ex.Message);
        }

        [TestCase("talk")]
        [TestCase("work")]
        public void ApiKeepsCharacterAndResponseInstructionsWithoutChangingSampling(string mode)
        {
            var payload=YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest {
                Mode=mode,Message="こんにちは",CharacterName="ユイ",CustomInstruction="親しい友達のように話して",ResponseInstruction="結論から話して"
            },"gpt-test");
            StringAssert.Contains("ユイ",payload["instructions"].ToString());
            StringAssert.Contains("親しい友達",payload["input"].ToString());
            StringAssert.Contains("結論から",payload["input"].ToString());
            Assert.That(payload["temperature"],Is.Null);
            Assert.That(payload["top_p"],Is.Null);
        }
        [Test]
        public void BuildResponsesPayload_IncludesStructuredSchemaAndAttachedImage()
        {
            var request = new ChatRequest
            {
                Message = "これは何ですか？",
                CharacterName = "Yui",
                CustomInstruction = "少し明るめに話す",
                Context = new RequestContext
                {
                    ScreenContext = "前回の画像には猫が写っていました。",
                    Extra =
                    {
                        ["image_data_url"] = "data:image/jpeg;base64,AAAA",
                        ["image_detail"] = "high"
                    }
                }
            };

            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(request, "gpt-test");

            Assert.AreEqual("gpt-test", payload["model"]?.Value<string>());
            Assert.AreEqual("json_schema", payload["text"]?["format"]?["type"]?.Value<string>());
            Assert.AreEqual(false, payload["text"]?["format"]?["schema"]?["additionalProperties"]?.Value<bool>());
            Assert.IsNotNull(payload["text"]?["format"]?["schema"]?["properties"]?["spoken_text"]);
            Assert.AreEqual(700, payload["max_output_tokens"]?.Value<int>());
            var content = payload["input"]?[0]?["content"] as JArray;
            Assert.IsNotNull(content);
            Assert.AreEqual("input_text", content[0]?["type"]?.Value<string>());
            Assert.AreEqual("input_image", content[1]?["type"]?.Value<string>());
            Assert.AreEqual("high", content[1]?["detail"]?.Value<string>());
        }

        [Test]
        public void ParseChatResponse_ReadsResponsesOutputTextJson()
        {
            var raw = new JObject
            {
                ["output_text"] = new JObject
                {
                    ["text"] = "猫ちゃんですね。ふわふわで可愛いです。",
                    ["face"] = "Joy",
                    ["animation"] = "happy",
                    ["voice_style"] = "normal",
                    ["should_use_vision"] = false,
                    ["memory_action"] = "none",
                    ["should_tts"] = true
                }.ToString(Newtonsoft.Json.Formatting.None)
            }.ToString(Newtonsoft.Json.Formatting.None);

            var parsed = YuiDirectOpenAiClient.ParseChatResponse(raw);

            Assert.AreEqual("猫ちゃんですね。ふわふわで可愛いです。", parsed.Text);
            Assert.AreEqual("Joy", parsed.Face);
            Assert.IsTrue(parsed.ShouldTts);
        }

        [Test]
        public void BuildResponsesPayload_WorkModeUsesLongOutputBudgetAndSpeechSummarySchema()
        {
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(
                new ChatRequest
                {
                    Message = "詳しい作業結果を作って",
                    Mode = YuiChatRequestModes.Work
                },
                "gpt-test");

            Assert.AreEqual(2200, payload["max_output_tokens"]?.Value<int>());
            StringAssert.Contains("This is Work mode", payload["instructions"]?.Value<string>());
            StringAssert.Contains("spoken_text", payload["instructions"]?.Value<string>());
        }
    }
}
