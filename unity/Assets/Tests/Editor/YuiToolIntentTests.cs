using NUnit.Framework;
using YuiPhysicalAI.Api;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiToolIntentTests
    {
        [TestCase("猫のドット絵を作ってください！")]
        [TestCase("海辺を歩くロボットを描いて")]
        [TestCase("青い鳥の画像を生成してほしい")]
        [TestCase("Could you create an image of a lighthouse?")]
        [TestCase("Please draw a fox.")]
        public void SuggestsImageCreation(string text) =>
            Assert.AreEqual(YuiOpenAiAction.Image, YuiToolIntent.Suggest(text, null, false));

        [TestCase("この画像を編集して")]
        [TestCase("背景を透明にして")]
        [TestCase("背景を星空にして")]
        [TestCase("この写真の空を夕焼けに変えてください")]
        [TestCase("この写真をドット絵にして")]
        [TestCase("Please edit this image.")]
        [TestCase("Remove the background from this photo")]
        public void EditingRequiresAnActualImage(string text)
        {
            Assert.AreEqual(YuiOpenAiAction.Chat, YuiToolIntent.Suggest(text, null, false));
            Assert.AreEqual(YuiOpenAiAction.Image, YuiToolIntent.Suggest(text, null, true));
        }

        [TestCase("売上を月別に集計して")]
        [TestCase("資料を分析してくれる？")]
        [TestCase("このデータを棒グラフにして")]
        [TestCase("このCSVを集計してグラフを作って")]
        [TestCase("Analyze the uploaded data.")]
        [TestCase("Make a chart of sales by country.")]
        public void UsesSelectedDocumentForAnalysis(string text)
        {
            Assert.AreEqual(YuiOpenAiAction.Chat, YuiToolIntent.Suggest(text, " ", false));
            Assert.AreEqual(YuiOpenAiAction.Analyze, YuiToolIntent.Suggest(text, "資料.xlsx", false));
        }

        [TestCase("旅程をWordにまとめて")]
        [TestCase("予算管理用のExcelファイルを作って")]
        [TestCase("議事録をPDFにして")]
        [TestCase("PPTの資料を作成してください")]
        [TestCase("結果をCSVで出力して")]
        [TestCase("Create a Word document about cats.")]
        [TestCase("Export the results as a CSV")]
        [TestCase("Please create a spreadsheet for my expenses")]
        [TestCase("1,2,4,8をグラフ化して")]
        public void ExplicitOutputsCanStartWithoutAttachments(string text) =>
            Assert.AreEqual(YuiOpenAiAction.Analyze, YuiToolIntent.Suggest(text, null, false));

        [TestCase(null)]
        [TestCase("  ")]
        [TestCase(" /image 猫を描いて")]
        [TestCase("/analyze CSVを作って")]
        [TestCase("/search 画像を生成して")]
        [TestCase("この資料を要約して")]
        [TestCase("画像生成ってできる？")]
        [TestCase("画像を生成しないで、作り方だけ教えて")]
        [TestCase("作らないで。例として、猫の絵を描いて")]
        [TestCase("『猫の絵を描いて』")]
        [TestCase("Excelファイルの作り方を説明して")]
        [TestCase("Excelの関数を作って")]
        [TestCase("この文章を編集して")]
        [TestCase("絵を描いている人は誰？")]
        [TestCase("Please do not generate an image")]
        [TestCase("How can I create a CSV?")]
        [TestCase("Can you explain how to edit this image?")]
        [TestCase("Create a prompt for an image")]
        [TestCase("\"Create a PDF\"")]
        [TestCase("Draw a conclusion about this report")]
        [TestCase("Create a word list")]
        [TestCase("Please edit this paragraph")]
        public void AmbiguousMessagesStayInChatEvenWithAttachments(string text)
        {
            Assert.AreEqual(YuiOpenAiAction.Chat, YuiToolIntent.Suggest(text, null, true));
            Assert.AreEqual(YuiOpenAiAction.Chat, YuiToolIntent.Suggest(text, "data.csv", false));
        }
    }
}
