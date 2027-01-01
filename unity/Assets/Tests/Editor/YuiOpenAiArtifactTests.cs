using System;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiOpenAiArtifactTests
    {
        private const string Container = "cntr_682d513bb0c48191b10bd4f8b0b3312200e64562acc2e0af";

        private static JObject Citation(string file = "cfile_123", string name = "集計結果.csv", string container = Container) =>
            new JObject
            {
                ["type"] = "container_file_citation",
                ["file_id"] = file,
                ["container_id"] = container,
                ["filename"] = name,
                ["url"] = "https://other.invalid/ignore"
            };

        private static JObject Response(params JObject[] citations)
        {
            return new JObject
            {
                ["status"] = "completed",
                ["output"] = new JArray
                {
                    new JObject { ["type"] = "code_interpreter_call", ["status"] = "completed", ["container_id"] = Container },
                    new JObject
                    {
                        ["type"] = "message", ["role"] = "assistant", ["phase"] = "final_answer",
                        ["content"] = new JArray(new JObject { ["type"] = "output_text",
                            ["text"] = "[Other](sandbox:/mnt/data/other.csv)", ["annotations"] = new JArray(citations) })
                    }
                }
            };
        }

        [Test]
        public void OnlyProviderCitationsFromThisContainerCanChooseFileIds()
        {
            var root = Response(Citation(), Citation("cfile_123", "duplicate.xlsx"),
                Citation("cfile_456", "other.csv", "cntr_unrelated"));
            var files = YuiOpenAiArtifact.FromResponse(root);
            Assert.AreEqual(1, files.Length);
            Assert.AreEqual("集計結果.csv", files[0].FileName);
            Assert.AreEqual($"https://api.openai.com/v1/containers/{Container}/files/cfile_123/content", files[0].DownloadUrl);
            Assert.IsEmpty(YuiOpenAiArtifact.FromResponse(Response()));
            Assert.IsEmpty(YuiOpenAiArtifact.FromResponse(null));
        }

        [TestCase("output[0].status", "failed")]
        [TestCase("output[0].type", "web_search_call")]
        [TestCase("output[1].role", "user")]
        [TestCase("output[1].phase", "commentary")]
        [TestCase("output[1].content[0].type", "refusal")]
        [TestCase("output[1].content[0].annotations[0].type", "url_citation")]
        [TestCase("status", "incomplete")]
        public void InvalidProvenanceIsIgnored(string path, string value)
        {
            var root = Response(Citation());
            root.SelectToken(path).Replace(new JValue(value));
            Assert.IsEmpty(YuiOpenAiArtifact.FromResponse(root));
        }

        [TestCase("../cfile_123")]
        [TestCase("file_123")]
        [TestCase("cfile_123?x=1")]
        [TestCase("cfile_123\n")]
        [TestCase("cfile_123%2fother")]
        [TestCase("cfile_１２３")]
        public void RejectsNoncanonicalIdentifiers(string file)
        {
            Assert.IsEmpty(YuiOpenAiArtifact.FromResponse(Response(Citation(file))));
            var invalidContainer = "cntr_bad/" + file;
            var root = Response(Citation(container: invalidContainer));
            root["output"][0]["container_id"] = invalidContainer;
            Assert.IsEmpty(YuiOpenAiArtifact.FromResponse(root));
        }

        [TestCase("../outside.pdf")]
        [TestCase("folder\\outside.csv")]
        [TestCase("/tmp/a.txt")]
        [TestCase("C:alternate.md")]
        [TestCase("a.pdf.exe")]
        [TestCase("a.html")]
        [TestCase("a.svg")]
        [TestCase(".hidden.csv")]
        [TestCase("a\n.csv")]
        public void RefusesUnsafePathsAndUnsupportedExtensions(string name)
        {
            Assert.IsEmpty(YuiOpenAiArtifact.FromResponse(Response(Citation(name: name))));
        }

        [Test]
        public void LimitsToFourDistinctFilesAndKeepsOrder()
        {
            var files = YuiOpenAiArtifact.FromResponse(Response(Citation("cfile_1", "a.csv"),
                Citation("cfile_2", "b.xlsx"), Citation("cfile_3", "c.png"),
                Citation("cfile_4", "d.pdf"), Citation("cfile_5", "e.md")));
            Assert.AreEqual(4, files.Length);
            Assert.AreEqual("d.pdf", files[3].FileName);
        }

        [Test]
        public void CreatesNewFilesWithoutOverwritingOrWritingInvalidSizes()
        {
            var folder = Path.Combine(Path.GetTempPath(), "yui-artifact-" + Guid.NewGuid().ToString("N"));
            var artifact = YuiOpenAiArtifact.FromResponse(Response(Citation(name: "CON.TXT")))[0];
            try
            {
                Assert.Throws<InvalidDataException>(() => artifact.Save(folder, Array.Empty<byte>()));
                Assert.Throws<InvalidDataException>(() => artifact.Save(folder, new byte[YuiOpenAiArtifact.MaxBytes + 1]));
                Assert.IsFalse(Directory.Exists(folder));
                Assert.AreEqual("Yui-CON.txt", artifact.FileName);
                var first = artifact.Save(folder, new byte[] { 65 });
                var second = artifact.Save(folder, new byte[] { 66 });
                Assert.AreNotEqual(first, second);
                Assert.AreEqual("A", File.ReadAllText(first));
                Assert.AreEqual("B", File.ReadAllText(second));
                Assert.AreEqual(Path.GetFullPath(folder), Path.GetDirectoryName(second));
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        }

        [Test]
        public void CleansSandboxReferencesWithoutTouchingWebSources()
        {
            var text = "作成した[集計表](sandbox:/mnt/data/result 1.csv)です。\n" +
                "`/mnt/data/chart.png` <sandbox:/mnt/data/test.pdf>\n" +
                "[詳細](https://example.org/mnt/data/report.pdf)";
            var clean = YuiOpenAiArtifact.CleanLinks(text);
            StringAssert.Contains("作成した集計表です。", clean);
            StringAssert.DoesNotContain("sandbox:", clean);
            StringAssert.DoesNotContain("/mnt/data/chart", clean);
            StringAssert.Contains("[詳細](https://example.org/mnt/data/report.pdf)", clean);
        }
    }
}
