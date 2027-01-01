using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using YuiPhysicalAI.Api;
using YuiPhysicalAI.Platform;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiOpenAiDocumentTests
    {
        private const string OfficeMime = "application/vnd.openxmlformats-officedocument.";
        private string folder;
        [SetUp] public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "yui-doc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
        }
        [TearDown] public void TearDown() => Directory.Delete(folder, true);

        [TestCase("txt")]
        [TestCase("MD")]
        [TestCase("csv")]
        [TestCase("json")]
        [TestCase("log")]
        [TestCase("tsv")]
        public void TextPartPreservesUserContentButOmitsBOMAndLocalPath(string extension)
        {
            string name = "手元の 資料." + extension;
            string path = Path.Combine(folder, name);
            const string original = "見出し\t2\r\n\"} ] }\n<end>📚";
            File.WriteAllText(path, original, new UTF8Encoding(true));
            var doc = YuiOpenAiDocument.Load(path);
            Assert.AreEqual(name, doc.FileName);
            Assert.IsNotNull(YuiPickedFilePolicy.Validate(path, YuiFilePurpose.Image));
            var part = doc.ToInputPart();
            Assert.AreEqual("input_text", (string)part["type"]);
            string text = (string)part["text"];
            StringAssert.DoesNotContain(folder, text);
            var data = JObject.Parse(text.Substring(text.IndexOf('\n') + 1));
            Assert.AreEqual(original, (string)data["content"]);
            Assert.AreEqual(name, (string)data["filename"]);
            Assert.AreEqual(2, data.Count);
            if (extension != "csv") Assert.IsTrue(JToken.DeepEquals(part, doc.ToAnalysisInputPart()));
        }

        [Test]
        public void AnalysisKeepsOriginalCsvBytesAndChatUsesReferenceText()
        {
            var path = Path.Combine(folder, "集計.CSV");
            File.WriteAllText(path, "品名,金額\r\n\"りんご,小\",123\r\n", new UTF8Encoding(true));
            var original = File.ReadAllBytes(path);
            var doc = YuiOpenAiDocument.Load(path);
            File.Delete(path);
            Assert.AreEqual("input_text", (string)doc.ToInputPart()["type"]);
            var file = doc.ToAnalysisInputPart();
            Assert.AreEqual("input_file", (string)file["type"]);
            Assert.AreEqual("集計.CSV", (string)file["filename"]);
            Assert.AreEqual("data:text/csv;base64," + Convert.ToBase64String(original), (string)file["file_data"]);
            StringAssert.DoesNotContain(folder, file.ToString());
        }

        private static void AddPart(ZipArchive archive, string path, string value)
        {
            using var stream = archive.CreateEntry(path).Open();
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(value);
        }

        private static byte[] Office(string main = "xl/workbook.xml", string kind = "spreadsheetml.sheet",
            string root = "workbook", string issue = "")
        {
            using var memory = new MemoryStream();
            using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
            {
                string type = issue == "macroMime" ? "application/vnd.ms-excel.sheet.macroEnabled.main+xml" : OfficeMime + kind + ".main+xml";
                AddPart(archive, "[Content_Types].xml", "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'>" +
                    $"<Override PartName='/{main}' ContentType='{type}'/></Types>");
                if (issue != "unlinked")
                    AddPart(archive, "_rels/.rels", "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>" +
                        $"<Relationship Id='r1' Type='http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument' Target='/{main}'/>" +
                        (issue == "external" ? "<Relationship Id='r2' Type='external' TargetMode='External' Target='https://invalid.test/'/>" : "") +
                        "</Relationships>");
                AddPart(archive, main, $"<{root} xmlns='http://schemas.openxmlformats.org/{kind.Split('.')[0]}/2006/main'/>");
                if (issue == "macroFile") AddPart(archive, "xl/vbaProject.bin", "fixture");
                if (issue == "traversal") AddPart(archive, "xl/../secret.txt", "fixture");
                if (issue == "duplicate") AddPart(archive, main, "duplicate");
                if (issue == "dtd") AddPart(archive, "xl/test.xml", "<!DOCTYPE a SYSTEM 'file:///invalid'><a/>");
                if (issue == "broken") AddPart(archive, "xl/test.xml", "<unclosed>");
                if (issue == "expanded")
                {
                    using var writer = archive.CreateEntry("xl/media/large.bin").Open();
                    var zeros = new byte[1024 * 1024];
                    for (int i = 0; i < 32; i++) writer.Write(zeros, 0, zeros.Length);
                }
            }
            var bytes = memory.ToArray();
            if (issue == "badCrc") bytes[BitConverter.ToInt32(bytes, bytes.Length - 6) + 16] ^= 1;
            if (issue == "truncated") Array.Resize(ref bytes, bytes.Length - 10);
            return bytes;
        }

        [TestCase("XLSX", "xl/workbook.xml", "spreadsheetml.sheet", "workbook")]
        [TestCase("docx", "word/document.xml", "wordprocessingml.document", "document")]
        [TestCase("pptx", "ppt/presentation.xml", "presentationml.presentation", "presentation")]
        public void OfficeFilesUseOriginalSnapshotForChatAndAnalysis(string ext, string main, string kind, string root)
        {
            var path = Path.Combine(folder, "資料." + ext);
            var original = Office(main, kind, root);
            File.WriteAllBytes(path, original);
            var doc = YuiOpenAiDocument.Load(path);
            File.Delete(path);
            var file = doc.ToInputPart();
            Assert.AreEqual("input_file", (string)file["type"]);
            Assert.AreEqual(Path.GetFileName(path), (string)file["filename"]);
            Assert.AreEqual("data:" + OfficeMime + kind + ";base64," + Convert.ToBase64String(original), (string)file["file_data"]);
            Assert.IsTrue(JToken.DeepEquals(file, doc.ToAnalysisInputPart()));
            StringAssert.DoesNotContain(folder, file.ToString());
        }

        [TestCase("xlsx", "badCrc")]
        [TestCase("xlsx", "truncated")]
        [TestCase("xlsx", "expanded")]
        [TestCase("xlsx", "broken")]
        [TestCase("xlsx", "unlinked")]
        [TestCase("xlsx", "macroFile")]
        [TestCase("xlsx", "macroMime")]
        [TestCase("xlsx", "external")]
        [TestCase("xlsx", "traversal")]
        [TestCase("xlsx", "duplicate")]
        [TestCase("xlsx", "dtd")]
        [TestCase("docx", "renamed")]
        [TestCase("pptx", "renamed")]
        [TestCase("xlsm", "renamed")]
        public void RejectsInvalidOrUnsafeSpreadsheetsBeforeCreatingAnAttachment(string ext, string issue)
        {
            var path = Path.Combine(folder, "資料." + ext);
            File.WriteAllBytes(path, Office(issue: issue));
            var failure = Assert.Throws<InvalidDataException>(() => YuiOpenAiDocument.Load(path));
            StringAssert.DoesNotContain(folder, failure.Message);
            Assert.IsTrue(File.Exists(path));
        }

        [Test]
        public void PdfIsAPrivateSnapshotAndOriginalSurvivesPickerDisposal()
        {
            string path = Path.Combine(folder, "旅程.PDF");
            var original = Encoding.ASCII.GetBytes("%PDF-1.7\n%fixture\n%%EOF");
            File.WriteAllBytes(path, original);
            YuiOpenAiDocument doc;
            using (var result = new YuiFilePicker.Result(true, path, null))
            {
                Assert.IsFalse(result.TemporaryCopy);
                doc = YuiOpenAiDocument.Load(result.Path);
            }
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            File.WriteAllText(path, "later edit");
            var part = doc.ToInputPart();
            Assert.AreEqual("input_file", (string)part["type"]);
            Assert.IsTrue(JToken.DeepEquals(part, doc.ToAnalysisInputPart()));
            Assert.AreEqual("旅程.PDF", (string)part["filename"]);
            Assert.AreEqual("data:application/pdf;base64," + Convert.ToBase64String(original), (string)part["file_data"]);
            StringAssert.DoesNotContain(folder, part.ToString());
            part["file_data"] = "changed";
            Assert.AreNotEqual("changed", (string)doc.ToInputPart()["file_data"]);
        }

        [TestCase("empty.txt", "")]
        [TestCase("whitespace.txt", "\ufeff \r\n")]
        [TestCase("not-a-pdf.pdf", "plain text")]
        [TestCase("renamed.xlsx", "plain text")]
        [TestCase("binary.csv", "abc\0rest")]
        [TestCase("file.txt.exe", "not a document")]
        [TestCase("renamed.pdf.jpg", "not a document")]
        [TestCase("image.png", "not a document")]
        public void RejectsInvalidOrUnrelatedInputs(string name, string contents)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, contents, new UTF8Encoding(false));
            Assert.Throws<InvalidDataException>(() => YuiOpenAiDocument.Load(path));
            Assert.IsTrue(File.Exists(path));
        }

        [Test]
        public void DoesNotSilentlyReplaceInvalidUtf8()
        {
            var path = Path.Combine(folder, "invalid.txt");
            File.WriteAllBytes(path, new byte[] { 0xff, 0x00, 0x61 });
            StringAssert.Contains("UTF-8", Assert.Throws<InvalidDataException>(() => YuiOpenAiDocument.Load(path)).Message);
        }

        [TestCase("report.pdf", YuiPickedFilePolicy.MaxPdfBytes)]
        [TestCase("report.docx", YuiPickedFilePolicy.MaxBinaryDocumentBytes)]
        [TestCase("report.txt", YuiPickedFilePolicy.MaxTextBytes)]
        public void PerFormatLimitCheckedBeforeDecoding(string name, int max)
        {
            string path = Path.Combine(folder, name);
            using (var stream = File.Create(path)) stream.SetLength(max);
            Assert.IsNull(YuiPickedFilePolicy.Validate(path, YuiFilePurpose.Document));
            using (var stream = File.OpenWrite(path)) stream.SetLength(max + 1);
            Assert.IsNotNull(YuiPickedFilePolicy.Validate(path, YuiFilePurpose.Document));
            Assert.Throws<InvalidDataException>(() => YuiOpenAiDocument.Load(path));
        }

        [Test]
        public void RejectsOverlongTextInsteadOfSendingAPartialDocument()
        {
            string path = Path.Combine(folder, "long.md");
            File.WriteAllText(path, new string('桜', YuiOpenAiDocument.MaxTextCharacters));
            Assert.AreEqual("input_text", (string)YuiOpenAiDocument.Load(path).ToInputPart()["type"]);
            File.AppendAllText(path, "。");
            Assert.Throws<InvalidDataException>(() => YuiOpenAiDocument.Load(path));
        }
    }
}
