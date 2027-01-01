using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using YuiPhysicalAI.Api;
using Client = YuiPhysicalAI.Api.YuiDirectOpenAiClient;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiOpenAiExtrasTests
    {
        [TestCase(" /ImAgE　空 ", YuiOpenAiAction.Image, "空")]
        [TestCase("/analyze\n集計", YuiOpenAiAction.Analyze, "集計")]
        [TestCase("/images x", YuiOpenAiAction.Chat, "/images x")]
        [TestCase("例 /image 空", YuiOpenAiAction.Chat, "例 /image 空")]
        [TestCase("絵を描いて", YuiOpenAiAction.Chat, "絵を描いて")]
        public void OnlyAnExplicitCommandActivatesAHostedTool(string input, YuiOpenAiAction expected, string text)
        {
            Assert.AreEqual(expected, Client.ActionFor(input, out var prompt));
            Assert.AreEqual(text, prompt);
        }

        [TestCase("/image")]
        [TestCase("/ANALYZE \n")]
        [TestCase("/search　")]
        public void MissingPromptFailsBeforeSend(string message)
        {
            Assert.Throws<InvalidOperationException>(() =>
                Client.BuildToolPayload(new ChatRequest { Message = message }, null, null));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ImageOnlyReceivesPromptAndOptionalImage(bool edit)
        {
            var request = new ChatRequest { Message = "/image blue sky", CharacterName = "PrivateName",
                CustomInstruction = "PrivateStyle", ResponseInstruction = "PrivateTone" };
            request.Context.ScreenContext = "PrivateContext";
            request.Context.Extra[YuiPhysicalAI.Avatar.YuiCharacterMemoryStore.ContextKey] = "PrivateMemory";
            if (edit) request.Context.Extra["image_data_url"] = "data:image/png;base64,AQ==";
            var payload = Client.BuildToolPayload(request, "test-model", null);
            Assert.AreEqual("test-model", (string)payload["model"]);
            Assert.AreEqual("image_generation", (string)payload["tools"][0]["type"]);
            Assert.AreEqual("image_generation", (string)payload["tool_choice"]["type"]);
            Assert.AreEqual(1, (int)payload["max_tool_calls"]);
            Assert.IsFalse((bool)payload["store"]);
            Assert.IsNull(payload["text"]);
            Assert.IsNull(payload["include"]);
            var parts = (JArray)payload["input"][0]["content"];
            Assert.AreEqual(edit ? 2 : 1, parts.Count);
            Assert.AreEqual("blue sky", (string)parts[0]["text"]);
            if (edit) Assert.AreEqual("data:image/png;base64,AQ==", (string)parts[1]["image_url"]);
            StringAssert.DoesNotContain("Private", payload.ToString());
            Assert.AreEqual("/image blue sky", request.Message);
        }

        [Test]
        public void DocumentDoesNotEnableOtherToolsImplicitlyAndAnalysisUsesOriginalBytes()
        {
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".csv");
            var bytes = Encoding.UTF8.GetBytes("item,count\r\n\"a,b\",2\r\n");
            YuiOpenAiDocument file;
            try { File.WriteAllBytes(path, bytes); file = YuiOpenAiDocument.Load(path); }
            finally { File.Delete(path); }
            JObject Payload(string message) => Client.BuildToolPayload(new ChatRequest { Message = message }, null, file);
            Assert.Throws<InvalidOperationException>(() => Payload("/image sky"));
            Assert.IsNull(Payload("東京の天気を調べて")["tools"]);
            Assert.IsNull(Payload("東京の天気を調べて")["include"]);
            var search = Payload("/search 天気");
            Assert.AreEqual("required", (string)search["tool_choice"]);
            Assert.AreEqual("web_search", (string)search["tools"][0]["type"]);
            Assert.AreEqual("web_search_call.action.sources", (string)search["include"][0]);
            var analysis = Payload("/analyze 集計して");
            Assert.AreEqual("code_interpreter", (string)analysis["tools"][0]["type"]);
            Assert.AreEqual("1g", (string)analysis["tools"][0]["container"]["memory_limit"]);
            Assert.AreEqual("required", (string)analysis["tool_choice"]);
            Assert.IsNull(analysis["include"]);
            Assert.IsTrue((bool)analysis["text"]["format"]["strict"]);
            Assert.IsFalse((bool)analysis["store"]);
            Assert.AreEqual(1, ((JArray)analysis["tools"]).Count);
            var parts = (JArray)analysis["input"][0]["content"];
            Assert.AreEqual("input_file", (string)parts[0]["type"]);
            Assert.AreEqual(Path.GetFileName(path), (string)parts[0]["filename"]);
            Assert.AreEqual("data:text/csv;base64," + Convert.ToBase64String(bytes), (string)parts[0]["file_data"]);
            Assert.AreEqual("集計して", (string)parts[1]["text"]);
        }

        private static JObject WithAnswer(string text, JObject annotation)
        {
            return new JObject { ["status"] = "completed", ["output"] = new JArray(new JObject {
                ["type"] = "message", ["role"] = "assistant", ["content"] = new JArray(new JObject {
                    ["type"] = "output_text", ["text"] = new JObject { ["text"] = text }.ToString(),
                    ["annotations"] = new JArray(annotation) })
            }) };
        }

        [Test]
        public void OrdinaryCitationsStayVisibleAndOutOfSpeech()
        {
            var root = WithAnswer("答えです。", JObject.Parse("{'type':'url_citation','url':'https://example.org/page','title':'Source'}"));
            var result = Client.ParseToolResult(root.ToString(), YuiOpenAiAction.Chat, false, "ja");
            StringAssert.Contains("https://example.org/page", result.Answer.Text);
            Assert.AreEqual("答えです。", result.Answer.SpokenText);
            Assert.IsEmpty(result.Files);
        }

        [Test]
        public void AnalysisRequiresCompletedCallAndExposesOnlyAttributedFiles()
        {
            var root = WithAnswer("合計2です。[結果](sandbox:/mnt/data/result.csv)",
                JObject.Parse("{'type':'container_file_citation','file_id':'cfile_123','container_id':'cntr_123','filename':'result.csv'}"));
            var call = JObject.Parse("{'type':'code_interpreter_call','status':'failed','container_id':'cntr_123'}");
            ((JArray)root["output"]).Insert(0, call);
            YuiOpenAiResult Parse() => Client.ParseToolResult(root.ToString(), YuiOpenAiAction.Analyze, false, "ja");
            Assert.Throws<InvalidOperationException>(() => Parse());
            call["status"] = "completed";
            var result = Parse();
            Assert.AreEqual(1, result.Files.Length);
            Assert.AreEqual("result.csv", result.Files[0].FileName);
            StringAssert.Contains("合計2", result.Answer.Text);
            StringAssert.DoesNotContain("sandbox:", result.Answer.Text);
            StringAssert.DoesNotContain("sandbox:", result.Answer.SpokenText);
        }

        [Test]
        public void UnverifiedSandboxLinkCannotPromiseADownload()
        {
            var root = WithAnswer("合計2です。[結果](sandbox:/mnt/data/result.csv)",
                JObject.Parse("{'type':'container_file_citation','file_id':'cfile_123','container_id':'cntr_other','filename':'result.csv'}"));
            ((JArray)root["output"]).Insert(0, JObject.Parse("{'type':'code_interpreter_call','status':'completed','container_id':'cntr_123'}"));
            var result = Client.ParseToolResult(root.ToString(), YuiOpenAiAction.Analyze, false, "ja");
            Assert.IsEmpty(result.Files);
            StringAssert.Contains("合計2", result.Answer.Text);
            StringAssert.Contains("保存できるファイルは返されませんでした", result.Answer.Text);
            StringAssert.DoesNotContain("sandbox:", result.Answer.SpokenText);
        }

        [Test]
        public void OnlyCompletedImagesWithinBoundsAreAccepted()
        {
            const string sample = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=";
            var call = new JObject { ["type"] = "image_generation_call", ["status"] = "completed", ["result"] = sample };
            var root = new JObject { ["status"] = "completed", ["output"] = new JArray(call) };
            YuiOpenAiResult Parse() => Client.ParseToolResult(root.ToString(), YuiOpenAiAction.Image, false, "ja");
            var bytes = Convert.FromBase64String(sample);
            var result = Parse();
            CollectionAssert.AreEqual(bytes, result.Png);
            Assert.IsTrue(result.Answer.ShouldTts);
            root["status"] = "incomplete";
            Assert.Throws<InvalidOperationException>(() => Parse());
            root["status"] = "completed";
            call["result"] = "bad!";
            Assert.Throws<InvalidOperationException>(() => Parse());
            call["result"] = Convert.ToBase64String(bytes, 0, 33);
            Assert.Throws<InvalidOperationException>(() => Parse());
            bytes[18] = 8; // width 2049
            call["result"] = Convert.ToBase64String(bytes);
            Assert.Throws<InvalidOperationException>(() => Parse());
        }
    }
}
